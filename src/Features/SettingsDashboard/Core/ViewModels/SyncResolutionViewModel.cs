using System;
using System.Threading.Tasks;
using System.Windows.Input;
using Synthetic.Features.SettingsDashboard.Adapters;
using Synthetic.Features.SettingsDashboard.Models;
using Synthetic.Platform.UI;

namespace Synthetic.Features.SettingsDashboard.ViewModels
{
    /// <summary>
    /// Pure <c>Core</c> ViewModel for resolving linked-settings drift via Pull, Push, or Ignore.
    /// </summary>
    public sealed class SyncResolutionViewModel : ViewModelBase
    {
        private readonly ICoalescedRevitDispatcher<ISettingsSyncAdapter> _dispatcher;
        private readonly IUserPromptService? _userPromptService;
        private bool _syncStarted;

        /// <summary>
        /// Initializes a new instance of the <see cref="SyncResolutionViewModel"/> class.
        /// </summary>
        public SyncResolutionViewModel(
            string filePath,
            ICoalescedRevitDispatcher<ISettingsSyncAdapter> dispatcher,
            IUserPromptService? userPromptService = null)
        {
            FilePath = filePath ?? string.Empty;
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
            _userPromptService = userPromptService;

            DetailText = $"The active project configuration settings differ from the linked external settings file:\n{FilePath}\n\nChoose how to resolve this conflict:";

            PullCommand = new RelayCommand(
                _ => ActiveSyncTask = ExecuteSyncAsync(SyncOperationKind.Pull),
                _ => !HasDispatchedSync && !_dispatcher.IsBusy);

            PushCommand = new RelayCommand(
                _ => ActiveSyncTask = ExecuteSyncAsync(SyncOperationKind.Push),
                _ => !HasDispatchedSync && !_dispatcher.IsBusy);

            IgnoreCommand = new RelayCommand(_ => RequestClose?.Invoke(false));
        }

        /// <summary>
        /// Gets the linked settings file path.
        /// </summary>
        public string FilePath { get; }

        /// <summary>
        /// Gets the conflict resolution prompt text.
        /// </summary>
        public string DetailText { get; }

        /// <summary>
        /// Gets a value indicating whether a Pull or Push dispatch has been initiated.
        /// </summary>
        public bool HasDispatchedSync
        {
            get => _syncStarted;
            private set
            {
                if (SetProperty(ref _syncStarted, value))
                {
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        /// <summary>
        /// Gets the task for the dispatched sync operation, if any.
        /// </summary>
        public Task<RevitDispatchOutcome<SyncOperationOutcome>>? ActiveSyncTask { get; private set; }

        /// <summary>
        /// Gets the command that pulls settings from the linked file into the project.
        /// </summary>
        public ICommand PullCommand { get; }

        /// <summary>
        /// Gets the command that pushes settings from the project to the linked file.
        /// </summary>
        public ICommand PushCommand { get; }

        /// <summary>
        /// Gets the command that dismisses resolution without syncing.
        /// </summary>
        public ICommand IgnoreCommand { get; }

        /// <summary>
        /// Raised when the resolution window should close with the specified <c>DialogResult</c>.
        /// </summary>
        public event Action<bool>? RequestClose;

        /// <summary>
        /// Dispatches a Pull or Push operation over <see cref="ICoalescedRevitDispatcher{ISettingsSyncAdapter}"/>,
        /// closes the modal dialog so Revit's idle loop can execute the turn, and surfaces the outcome.
        /// </summary>
        public async Task<RevitDispatchOutcome<SyncOperationOutcome>> ExecuteSyncAsync(SyncOperationKind kind)
        {
            if (HasDispatchedSync)
            {
                return RevitDispatchOutcome<SyncOperationOutcome>.Failed(
                    DispatchStatus.BusyRejected,
                    "A settings synchronization operation has already been dispatched.");
            }

            HasDispatchedSync = true;

            Task<RevitDispatchOutcome<SyncOperationOutcome>> dispatchTask;
            try
            {
                dispatchTask = _dispatcher.DispatchAsync(
                    (kind, FilePath),
                    (adapter, req, ct, _) => req.kind == SyncOperationKind.Pull
                        ? adapter.PullFromLinkedFile(req.FilePath, ct)
                        : adapter.PushToLinkedFile(req.FilePath, ct),
                    RevitDispatchMode.RejectIfBusy);
            }
            catch (Exception ex)
            {
                var faultOutcome = RevitDispatchOutcome<SyncOperationOutcome>.Failed(
                    DispatchStatus.Faulted,
                    ex.Message);
                SurfaceOutcomeSafe(kind, faultOutcome);
                RequestClose?.Invoke(true);
                return faultOutcome;
            }

            // Close the modal resolution dialog before awaiting so Revit's idle loop can run the ExternalEvent.
            RequestClose?.Invoke(true);

            RevitDispatchOutcome<SyncOperationOutcome> outcome;
            try
            {
                outcome = await dispatchTask;
            }
            catch (Exception ex)
            {
                outcome = RevitDispatchOutcome<SyncOperationOutcome>.Failed(
                    DispatchStatus.Faulted,
                    ex.Message);
            }

            SurfaceOutcomeSafe(kind, outcome);
            return outcome;
        }

        private void SurfaceOutcomeSafe(SyncOperationKind kind, RevitDispatchOutcome<SyncOperationOutcome> outcome)
        {
            if (_userPromptService == null)
            {
                return;
            }

            try
            {
                string errorTitle = kind == SyncOperationKind.Pull ? "Pull Error" : "Push Error";

                if (outcome.Status == DispatchStatus.Succeeded)
                {
                    if (outcome.Value?.Succeeded == true)
                    {
                        string successMessage = kind == SyncOperationKind.Pull
                            ? "Successfully pulled configuration settings into the project."
                            : "Successfully pushed project settings to the linked configuration file.";
                        _userPromptService.ShowMessage(successMessage, "Settings Synced");
                    }
                    else
                    {
                        _userPromptService.ShowMessage(
                            outcome.Value?.ErrorMessage ?? "The settings sync operation failed.",
                            errorTitle);
                    }

                    return;
                }

                string failureMessage = outcome.Status switch
                {
                    DispatchStatus.DocumentClosed => outcome.ErrorMessage
                        ?? "The target Revit document was closed before settings could be synchronized.",
                    DispatchStatus.DocumentMismatch => outcome.ErrorMessage
                        ?? "The active Revit document no longer matches the document that opened the sync notification.",
                    DispatchStatus.NoActiveDocument => outcome.ErrorMessage
                        ?? "No active Revit document is available to synchronize settings.",
                    DispatchStatus.RaiseDenied => outcome.ErrorMessage
                        ?? "Revit could not schedule the settings synchronization event.",
                    DispatchStatus.BusyRejected => outcome.ErrorMessage
                        ?? "A settings synchronization operation is already in progress.",
                    DispatchStatus.Cancelled => outcome.ErrorMessage
                        ?? "The settings synchronization operation was cancelled.",
                    _ => outcome.ErrorMessage
                        ?? "An unexpected error occurred while synchronizing settings."
                };

                _userPromptService.ShowMessage(failureMessage, errorTitle);
            }
            catch (Exception)
            {
                // Non-throwing command boundary: never propagate UI prompt failures from async command continuations.
            }
        }
    }
}
