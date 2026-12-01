using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.Revit.DB;
using Synthetic.RevitDOM.Operations.Diffing;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Translation;
using Synthetic.RevitDOM.Operations;
using Synthetic.RevitDOM;
using Synthetic.Features.StandardsManagement;
using Synthetic.Features.StandardsManagement.Adapters;
using Synthetic.Features.StandardsManagement.ViewModels;
using Synthetic.Platform.UI;
using Synthetic.Platform.Settings;
using Synthetic.Features.StandardsManagement.Settings;
using SyntheticTests.Modules.RevitDOM;

namespace SyntheticTests.Modules.StandardsManagement
{
    public static class DashboardTestFactory
    {
        public static ProjectStandardsDashboardViewModel Create(
            Document doc,
            IFileDialogService dialogService = null,
            IStandardsExportService exportService = null,
            StandardsSettings settings = null,
            IUserPromptService userPromptService = null,
            IFindReplaceService findReplaceService = null,
            IStandardsExtractionOrchestrator orchestrator = null,
            IPocoIdentityService pocoIdentityService = null,
            IDiffEngine<IEnumerable<ObjectModel>, Document> diffEngine = null,
            IStandardSerializationEngine serializationEngine = null,
            IStandardsExecutionPipeline pipeline = null)
        {
            dialogService ??= new FakeFileDialogService();
            if (exportService == null) 
            {
                var guardrail = new FakeGuardrailPromptService();
                exportService = new StandardsExportService(guardrail, dialogService);
            }
            userPromptService ??= new FakeUserPromptService();
            findReplaceService ??= new FindReplaceService();
            serializationEngine ??= new StandardSerializationEngine();
            pocoIdentityService ??= new PocoIdentityService();
            diffEngine ??= new PocoToRevitDiffEngine(new FakeIdentityService());
            orchestrator ??= new StandardsExtractionOrchestrator(new FakeIdentityService(), serializationEngine);
            pipeline ??= new StandardsExecutionPipeline(serializationEngine, exportService, new FakeFamilyEnforcer());

            ProjectStandardsDashboardViewModel vm = null;
            var standardsDispatcher = new DirectStandardsDispatcher(
                new RevitStandardsManagementAdapter(null, doc, () => vm?.MockOpenDocuments, serializationEngine, orchestrator));

            vm = new ProjectStandardsDashboardViewModel(
                doc,
                dialogService,
                exportService,
                settings,
                userPromptService,
                findReplaceService,
                orchestrator,
                pocoIdentityService,
                diffEngine,
                serializationEngine,
                pipeline,
                standardsDispatcher
            );

            // Match test setup
            vm.ShowDocumentSelectionDialog = dialogVM =>
            {
                foreach (var docItem in dialogVM.OpenDocuments)
                {
                    docItem.IsSelected = true;
                }
                return true;
            };

            vm.ShowMergeDialog = dialogVM =>
            {
                if (dialogVM.Items != null)
                {
                    var enumerator = dialogVM.Items.GetEnumerator();
                    if (enumerator.MoveNext())
                    {
                        dialogVM.SelectedItem = enumerator.Current;
                    }
                }
                return true;
            };

            return vm;
        }

        private sealed class DirectStandardsDispatcher : ICoalescedRevitDispatcher<IStandardsManagementAdapter>
        {
            private readonly IStandardsManagementAdapter _adapter;

            public DirectStandardsDispatcher(IStandardsManagementAdapter adapter)
            {
                _adapter = adapter;
            }

            public bool IsBusy => false;
            public event EventHandler IsBusyChanged { add { } remove { } }
            public void CancelCurrent() { }

            public Task<RevitDispatchOutcome<TOutcome>> DispatchAsync<TRequest, TOutcome>(
                TRequest request,
                Func<IStandardsManagementAdapter, TRequest, CancellationToken, IProgress<ProgressState>, TOutcome> operation,
                RevitDispatchMode mode = RevitDispatchMode.RejectIfBusy,
                IProgress<ProgressState> progress = null)
            {
                TOutcome result = operation(_adapter, request, CancellationToken.None, progress);
                return Task.FromResult(RevitDispatchOutcome<TOutcome>.Succeeded(result));
            }
        }
    }
}

