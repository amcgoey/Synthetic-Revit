using System;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Synthetic.Platform.UI
{
    /// <summary>
    /// Production Revit + WPF implementation of <see cref="ICoalescedRevitDispatcher{TAdapter}"/>.
    /// Manages one <see cref="IExternalEventHandler"/> and <see cref="ExternalEvent"/> per window session,
    /// validates <see cref="DocumentBindingMode"/> before binding <typeparamref name="TAdapter"/>,
    /// coalesces concurrent requests, and marshals outcomes safely to the captured WPF <see cref="Dispatcher"/>.
    /// </summary>
    /// <typeparam name="TAdapter">The slice adapter interface bound per Revit turn.</typeparam>
    public sealed class CoalescedExternalEventDispatcher<TAdapter> : CoalescedRevitDispatcherBase<TAdapter>
    {
        private sealed class Handler : IExternalEventHandler
        {
            private readonly CoalescedExternalEventDispatcher<TAdapter> _owner;
            private readonly string _name;

            public Handler(CoalescedExternalEventDispatcher<TAdapter> owner, string name)
            {
                _owner = owner;
                _name = name;
            }

            public void Execute(UIApplication app)
            {
                _owner.ExecuteTurn(app);
            }

            public string GetName() => _name;
        }

        private readonly Func<UIApplication, Document, TAdapter> _adapterFactory;
        private readonly DocumentBindingMode _bindingMode;
        private readonly Document? _pinnedDocument;
        private readonly Dispatcher _uiDispatcher;
        private readonly Func<UIApplication, Document?> _activeDocumentResolver;
        private readonly Func<string, string>? _faultMessageRedactor;
        private readonly ExternalEvent _externalEvent;
        private int _externalEventDisposed;

        /// <summary>
        /// Initializes a new instance of <see cref="CoalescedExternalEventDispatcher{TAdapter}"/>.
        /// </summary>
        /// <param name="adapterFactory">Per-turn factory invoked on the Revit thread after document validation succeeds.</param>
        /// <param name="pinnedDocument">Required when <paramref name="bindingMode"/> is <see cref="DocumentBindingMode.PinnedDocument"/>.</param>
        /// <param name="bindingMode">Document validation strategy for each Revit turn.</param>
        /// <param name="uiDispatcher">Optional WPF dispatcher; defaults to <c>Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher</c>.</param>
        /// <param name="cancelOnDispose">Whether <see cref="CoalescedRevitDispatcherBase{TAdapter}.Dispose()"/> cancels an in-flight turn's <see cref="CancellationToken"/>.</param>
        /// <param name="handlerName">Diagnostic name returned by <see cref="IExternalEventHandler.GetName"/>.</param>
        /// <param name="faultMessageRedactor">Optional redactor applied to <c>[DISPATCH_FAULT]</c> journal messages before logging.</param>
        public CoalescedExternalEventDispatcher(
            Func<UIApplication, Document, TAdapter> adapterFactory,
            Document? pinnedDocument = null,
            DocumentBindingMode bindingMode = DocumentBindingMode.PinnedDocument,
            Dispatcher? uiDispatcher = null,
            bool cancelOnDispose = true,
            string handlerName = "Synthetic Coalesced Dispatcher",
            Func<string, string>? faultMessageRedactor = null)
            : this(
                adapterFactory,
                pinnedDocument,
                bindingMode,
                uiDispatcher,
                cancelOnDispose,
                handlerName,
                activeDocumentResolver: null,
                faultMessageRedactor: faultMessageRedactor)
        {
        }

        internal CoalescedExternalEventDispatcher(
            Func<UIApplication, Document, TAdapter> adapterFactory,
            Document? pinnedDocument,
            DocumentBindingMode bindingMode,
            Dispatcher? uiDispatcher,
            bool cancelOnDispose,
            string handlerName,
            Func<UIApplication, Document?>? activeDocumentResolver,
            Func<string, string>? faultMessageRedactor = null)
            : base(cancelOnDispose)
        {
            _adapterFactory = adapterFactory ?? throw new ArgumentNullException(nameof(adapterFactory));
            _bindingMode = bindingMode;

            if (bindingMode == DocumentBindingMode.PinnedDocument && pinnedDocument == null)
            {
                throw new ArgumentNullException(
                    nameof(pinnedDocument),
                    "A pinned Document is required when DocumentBindingMode.PinnedDocument is selected.");
            }

            _pinnedDocument = pinnedDocument;
            _uiDispatcher = uiDispatcher ?? System.Windows.Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
            _activeDocumentResolver = activeDocumentResolver ?? (app => app.ActiveUIDocument?.Document);
            _faultMessageRedactor = faultMessageRedactor;

            var handler = new Handler(this, string.IsNullOrWhiteSpace(handlerName) ? "Synthetic Coalesced Dispatcher" : handlerName);
            _externalEvent = ExternalEvent.Create(handler);
        }

        /// <summary>
        /// Deterministic turn-execution seam for live Revit tests where <c>ricaun.RevitTest</c>
        /// executes synchronously inside Revit's main-thread callback.
        /// </summary>
        internal void ExecuteTurnForTest(UIApplication app)
        {
            if (app == null) throw new ArgumentNullException(nameof(app));
            ExecuteTurn(app);
        }

        /// <inheritdoc />
        protected override bool TryBindAdapter(
            object hostContext,
            CancellationToken cancellationToken,
            out TAdapter adapter,
            out DispatchStatus failureStatus,
            out string? failureMessage)
        {
            var app = (UIApplication)hostContext;

            if (!TryValidateDocument(app, out Document? validDocument, out failureStatus, out failureMessage))
            {
                adapter = default!;
                return false;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                adapter = default!;
                failureStatus = DispatchStatus.Cancelled;
                failureMessage = null;
                return false;
            }

            try
            {
                adapter = _adapterFactory(app, validDocument!);
                failureStatus = DispatchStatus.Succeeded;
                failureMessage = null;
                return true;
            }
            catch (OperationCanceledException)
            {
                adapter = default!;
                failureStatus = DispatchStatus.Cancelled;
                failureMessage = null;
                return false;
            }
            catch (Exception ex)
            {
                OnTurnFault(app, ex);
                adapter = default!;
                failureStatus = DispatchStatus.Faulted;
                failureMessage = ex.Message;
                return false;
            }
        }

        private bool TryValidateDocument(
            UIApplication app,
            out Document? validDocument,
            out DispatchStatus failureStatus,
            out string? failureMessage)
        {
            Document? activeDoc = _activeDocumentResolver(app);

            if (_bindingMode == DocumentBindingMode.PinnedDocument)
            {
                if (_pinnedDocument == null || !_pinnedDocument.IsValidObject)
                {
                    validDocument = null;
                    failureStatus = DispatchStatus.DocumentClosed;
                    failureMessage = "The pinned Revit document has been closed.";
                    return false;
                }

                if (activeDoc == null || !activeDoc.IsValidObject || !_pinnedDocument.Equals(activeDoc))
                {
                    validDocument = null;
                    failureStatus = DispatchStatus.DocumentMismatch;
                    failureMessage = "The active Revit document does not match the pinned document.";
                    return false;
                }

                validDocument = activeDoc;
                failureStatus = DispatchStatus.Succeeded;
                failureMessage = null;
                return true;
            }

            if (activeDoc == null || !activeDoc.IsValidObject)
            {
                validDocument = null;
                failureStatus = DispatchStatus.NoActiveDocument;
                failureMessage = "No active Revit document is available.";
                return false;
            }

            validDocument = activeDoc;
            failureStatus = DispatchStatus.Succeeded;
            failureMessage = null;
            return true;
        }

        /// <inheritdoc />
        protected override bool RaiseExternalEventCore()
        {
            if (Volatile.Read(ref _externalEventDisposed) != 0)
            {
                return false;
            }

            try
            {
                ExternalEventRequest result = _externalEvent.Raise();
                return result == ExternalEventRequest.Accepted || result == ExternalEventRequest.Pending;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        /// <inheritdoc />
        protected override void ScheduleExternalEventDispose()
        {
            if (_uiDispatcher.HasShutdownStarted || _uiDispatcher.HasShutdownFinished)
            {
                DisposeExternalEventCore();
                return;
            }

            try
            {
                _uiDispatcher.BeginInvoke(new Action(DisposeExternalEventCore));
            }
            catch (InvalidOperationException)
            {
                DisposeExternalEventCore();
            }
        }

        /// <inheritdoc />
        protected override void DisposeExternalEventCore()
        {
            if (Interlocked.Exchange(ref _externalEventDisposed, 1) != 0)
            {
                return;
            }

            try
            {
                _externalEvent.Dispose();
            }
            catch (ObjectDisposedException)
            {
            }
            catch (InvalidOperationException)
            {
            }
        }

        /// <inheritdoc />
        protected override void MarshalToUi(Action action)
        {
            if (_uiDispatcher.HasShutdownStarted || _uiDispatcher.HasShutdownFinished || _uiDispatcher.CheckAccess())
            {
                action();
                return;
            }

            try
            {
                _uiDispatcher.Invoke(action);
            }
            catch (OperationCanceledException)
            {
                action();
            }
            catch (InvalidOperationException)
            {
                action();
            }
        }

        /// <inheritdoc />
        protected override void OnTurnFault(object hostContext, Exception exception)
        {
            var app = (UIApplication)hostContext;
            try
            {
                string sanitizedMessage = (exception.Message ?? string.Empty)
                    .Replace('\r', ' ')
                    .Replace('\n', ' ')
                    .Trim();

                if (_faultMessageRedactor != null)
                {
                    sanitizedMessage = (_faultMessageRedactor(sanitizedMessage) ?? string.Empty)
                        .Replace('\r', ' ')
                        .Replace('\n', ' ')
                        .Trim();
                }

                string line = $"[DISPATCH_FAULT] {exception.GetType().FullName}: {sanitizedMessage}";
                app.Application.WriteJournalComment(line, false);
            }
            catch
            {
                // Telemetry must never mask the Faulted dispatch outcome.
            }
        }
    }
}
