using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Synthetic.Features.StandardsManagement;
using Synthetic.Features.StandardsManagement.Adapters;
using Synthetic.Features.StandardsManagement.Models;
using Synthetic.Features.StandardsManagement.Services;
using Synthetic.Features.StandardsManagement.Settings;
using Synthetic.Features.StandardsManagement.ViewModels;
using Synthetic.Platform.UI;
using Synthetic.RevitDOM.Operations;
using Synthetic.RevitDOM.Translation;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Modules.StandardsManagement
{
    public static class DashboardTestFactory
    {
        public static ProjectStandardsDashboardViewModel Create(
            Document doc,
            IFileDialogService? dialogService = null,
            IStandardsExportService? exportService = null,
            StandardsSettings? settings = null,
            IUserPromptService? userPromptService = null,
            IFindReplaceService? findReplaceService = null,
            IStandardsExtractionOrchestrator? orchestrator = null,
            IPocoIdentityService? pocoIdentityService = null,
            IStandardSerializationEngine? serializationEngine = null,
            IStandardsExecutionPipeline? pipeline = null,
            IStandardsDialogService? standardsDialogService = null,
            IExecutionSummaryDialogService? executionSummaryDialogService = null)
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
            orchestrator ??= new StandardsExtractionOrchestrator(new RevitIdentityService(), serializationEngine);
            pipeline ??= new StandardsExecutionPipeline(serializationEngine, exportService, new FakeFamilyEnforcer());
            standardsDialogService ??= new FakeStandardsDialogService();
            executionSummaryDialogService ??= new FakeExecutionSummaryDialogService();

            var adapter = new RevitStandardsManagementAdapter(
                null,
                doc,
                serializationEngine,
                orchestrator,
                pipeline);

            ActiveDocumentContext initialContext = adapter.GetActiveDocumentContext();
            if (settings != null)
            {
                initialContext.StandardsSettings = settings;
                if (!string.IsNullOrEmpty(settings.StandardsFilePath))
                {
                    var protectedSet = new HashSet<string>(initialContext.ProtectedPaths, StringComparer.OrdinalIgnoreCase)
                    {
                        System.IO.Path.GetFullPath(settings.StandardsFilePath)
                    };
                    initialContext.ProtectedPaths = new List<string>(protectedSet).AsReadOnly();
                }
            }

            var dispatcher = new SynchronousRevitDispatcher<IStandardsManagementAdapter>(adapter);

            return new ProjectStandardsDashboardViewModel(
                dispatcher,
                standardsDialogService,
                executionSummaryDialogService,
                dialogService,
                exportService,
                userPromptService,
                findReplaceService,
                pocoIdentityService,
                initialContext);
        }
    }
}
