using System;
using System.Threading.Tasks;
using System.Windows.Input;
using Synthetic.Features.SettingsDashboard.Adapters;
using Synthetic.Features.SettingsDashboard.Services;
using Synthetic.Platform.UI;

namespace Synthetic.Features.SettingsDashboard.ViewModels
{
    /// <summary>
    /// Pure <c>Core</c> ViewModel for the non-blocking settings drift toast notification.
    /// Defers <see cref="ICoalescedRevitDispatcher{ISettingsSyncAdapter}"/> disposal until any
    /// dispatched Pull/Push continuation completes, while disposing immediately on dismiss.
    /// </summary>
    public sealed class SyncToastViewModel : ViewModelBase, IDisposable
    {
        private readonly string _filePath;
        private readonly ICoalescedRevitDispatcher<ISettingsSyncAdapter> _dispatcher;
        private readonly ISettingsDashboardDialogService _dialogService;
        private readonly IUserPromptService? _userPromptService;
        private bool _resolveInvoked;
        private bool _hasPendingSyncDispatch;
        private bool _disposed;
        private bool _dispatcherDisposed;

        /// <summary>
        /// Initializes a new instance of the <see cref="SyncToastViewModel"/> class.
        /// </summary>
        public SyncToastViewModel(
            string filePath,
            ICoalescedRevitDispatcher<ISettingsSyncAdapter> dispatcher,
            ISettingsDashboardDialogService dialogService,
            IUserPromptService? userPromptService = null)
        {
            _filePath = filePath ?? string.Empty;
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
            _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
            _userPromptService = userPromptService;

            ResolveCommand = new RelayCommand(_ => ExecuteResolve(), _ => !_resolveInvoked);
            CloseCommand = new RelayCommand(_ => RequestClose?.Invoke());
        }

        /// <summary>
        /// Gets the command that opens the Sync Resolution modal dialog.
        /// </summary>
        public ICommand ResolveCommand { get; }

        /// <summary>
        /// Gets the command that dismisses the toast notification.
        /// </summary>
        public ICommand CloseCommand { get; }

        /// <summary>
        /// Raised when the toast window should close.
        /// </summary>
        public event Action? RequestClose;

        private void ExecuteResolve()
        {
            if (_resolveInvoked)
            {
                return;
            }

            _resolveInvoked = true;
            var resolutionVm = new SyncResolutionViewModel(_filePath, _dispatcher, _userPromptService);

            try
            {
                _dialogService.ShowSyncResolution(resolutionVm);
            }
            catch (Exception ex)
            {
                _userPromptService?.ShowMessage($"Failed to open resolution window: {ex.Message}", "Resolution Error");
            }
            finally
            {
                if (resolutionVm.HasDispatchedSync && resolutionVm.ActiveSyncTask != null)
                {
                    _hasPendingSyncDispatch = true;
                    _ = DisposeAfterCompletionAsync(resolutionVm.ActiveSyncTask);
                }

                RequestClose?.Invoke();
            }
        }

        private async Task DisposeAfterCompletionAsync(Task syncTask)
        {
            try
            {
                await syncTask;
            }
            catch (Exception)
            {
                // ExecuteSyncAsync already surfaces faults through a non-throwing boundary.
            }
            finally
            {
                DisposeDispatcher();
            }
        }

        private void DisposeDispatcher()
        {
            if (_dispatcherDisposed)
            {
                return;
            }

            _dispatcherDisposed = true;
            (_dispatcher as IDisposable)?.Dispose();
        }

        /// <summary>
        /// Disposes the underlying dispatcher immediately if no Pull/Push dispatch is in flight.
        /// </summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (!_hasPendingSyncDispatch)
            {
                DisposeDispatcher();
            }
        }
    }
}
