using System;
using System.Collections.Generic;
using System.Linq;
using Synthetic.RevitDOM.Models;

namespace Synthetic.Features.StandardsManagement
{
    /// <summary>
    /// Pure helper that maps <see cref="SerializationResultModel"/> outcomes into <see cref="ImportLogItem"/> entries.
    /// </summary>
    public static class ImportLogItemMapper
    {
        /// <summary>
        /// Maps a single <see cref="SerializationResultModel"/> outcome to an <see cref="ImportLogItem"/>.
        /// </summary>
        /// <param name="result">The serialization result to map.</param>
        /// <param name="isEnforced">Whether the corresponding item was staged for database enforcement.</param>
        public static ImportLogItem Map(SerializationResultModel result, bool isEnforced)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));

            ObjectModel? model = result.Model;
            string action = ResolveAction(result, isEnforced);

            string name = (model is ElementModel em)
                ? (em.Name ?? "Unnamed")
                : (model?.GetType().Name ?? "Unnamed");
            string className = (model is ElementModel emClass)
                ? (emClass.Class ?? "Unknown")
                : (model?.GetType().Name ?? "Unknown");
            if (className.Contains("."))
            {
                className = className.Split('.').Last();
            }

            string message = result.Success
                ? "Operation completed successfully."
                : (result.ErrorMessage ?? "Unknown error occurred.");
            if (!string.IsNullOrEmpty(result.Message))
            {
                message = result.Message!;
            }
            if (result.Warnings != null && result.Warnings.Count > 0)
            {
                message += " Warnings: " + string.Join(", ", result.Warnings);
            }

            return new ImportLogItem
            {
                Action = action,
                Class = className,
                ElementName = name,
                Message = message
            };
        }

        /// <summary>
        /// Maps a sequence of <see cref="SerializationResultModel"/> outcomes to <see cref="ImportLogItem"/> entries.
        /// </summary>
        /// <param name="results">The serialization results to map.</param>
        /// <param name="isEnforced">Predicate returning whether a model was staged for database enforcement.</param>
        public static List<ImportLogItem> MapAll(
            IEnumerable<SerializationResultModel> results,
            Func<ObjectModel?, bool> isEnforced)
        {
            if (results == null) throw new ArgumentNullException(nameof(results));
            if (isEnforced == null) throw new ArgumentNullException(nameof(isEnforced));

            var logItems = new List<ImportLogItem>();
            foreach (SerializationResultModel res in results)
            {
                logItems.Add(Map(res, isEnforced(res.Model)));
            }

            return logItems;
        }

        private static string ResolveAction(SerializationResultModel result, bool isEnforced)
        {
            if (!result.Success)
            {
                if (result.Action == StandardsPipelineConstants.ActionAliasSwapFailed)
                {
                    return StandardsPipelineConstants.ActionAliasFail;
                }

                if (result.Action == StandardsPipelineConstants.ActionRolledBack)
                {
                    return StandardsPipelineConstants.ActionRolledBack;
                }

                return result.OperationTarget == StandardsPipelineConstants.TargetFile
                    ? StandardsPipelineConstants.ActionSaveFailed
                    : StandardsPipelineConstants.ActionFailed;
            }

            if (!string.IsNullOrEmpty(result.Action))
            {
                return result.Action!;
            }

            if (result.OperationTarget == StandardsPipelineConstants.TargetFile)
            {
                return StandardsPipelineConstants.ActionSaved;
            }

            return isEnforced
                ? StandardsPipelineConstants.ActionCreated
                : StandardsPipelineConstants.ActionUpdated;
        }
    }
}
