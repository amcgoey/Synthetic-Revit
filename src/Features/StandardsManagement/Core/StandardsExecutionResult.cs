using System.Collections.Generic;
using Synthetic.Features.StandardsManagement.Models;
using Synthetic.Platform.Revit;

namespace Synthetic.Features.StandardsManagement
{
    public class StandardsExecutionResult
    {
        public bool Success { get; set; }
        public List<StandardsExecutionItem> Items { get; set; } = new List<StandardsExecutionItem>();
        public List<Synthetic.RevitDOM.Models.SerializationResultModel> RawResults { get; set; } = new List<Synthetic.RevitDOM.Models.SerializationResultModel>();
        public FailureProcessingReport FailureReport { get; set; } = new FailureProcessingReport();
        public ActiveDocumentContext ActiveDocument { get; set; } = new ActiveDocumentContext();
        public string ReportMarkdown { get; set; } = string.Empty;
        public string LogFilePath { get; set; } = string.Empty;
    }

    public static class StandardsPipelineConstants
    {
        public const string TargetDatabase = "Database";
        public const string TargetFile = "File";

        public const string ActionCanceled = "Canceled";
        public const string ActionFailed = "Failed";
        public const string ActionRolledBack = "Rolled Back";
        public const string ActionSaveFailed = "Save Failed";
        public const string ActionSaved = "Saved";
        public const string ActionCreated = "Created";
        public const string ActionUpdated = "Updated";
        public const string ActionUnchanged = "Unchanged";
        public const string ActionMergedAlias = "Merged Alias";
        public const string ActionAliasSwapFailed = "Alias Swap Failed";
        public const string ActionAliasFail = "Alias Fail";
        public const string ActionLegacyRenamed = "Renamed";
    }
}
