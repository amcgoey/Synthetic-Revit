using System;
using System.Collections.Generic;
using System.Linq;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Operations;

namespace Synthetic.Features.StandardsManagement
{
    public static class StandardsMergeUtility
    {
        /// <summary>
        /// Returns true if the model has a valid export/merge identity (non-empty Class and either a non-empty Name or a SheetNumber on an unnamed ViewSheet).
        /// </summary>
        public static bool HasValidIdentity(ObjectModel? model)
        {
            if (model == null) return false;

            if (model is ElementModel em)
            {
                if (string.IsNullOrWhiteSpace(em.Class)) return false;

                bool hasName = !string.IsNullOrWhiteSpace(em.Name);
                bool hasSheetNumber = em is ViewModel vm && !string.IsNullOrWhiteSpace(vm.SheetSettings?.SheetNumber);
                return (hasName || hasSheetNumber) && !string.IsNullOrWhiteSpace(StandardTypeMetadataRegistry.GetCanonicalKey(em));
            }

            return true;
        }

        /// <summary>
        /// Merges a list of existing standard elements with new standard elements, identifying duplicates via registry-owned canonical keys.
        /// </summary>
        public static List<ElementModel> Merge(List<ElementModel> existingElements, List<ElementModel> newElements, bool overwriteDuplicates)
        {
            var resultDict = new Dictionary<string, ElementModel>(StringComparer.OrdinalIgnoreCase);

            foreach (var el in existingElements)
            {
                if (HasValidIdentity(el))
                {
                    string key = StandardTypeMetadataRegistry.GetCanonicalKey(el);
                    resultDict[key] = el;
                }
            }

            foreach (var el in newElements)
            {
                if (HasValidIdentity(el))
                {
                    string key = StandardTypeMetadataRegistry.GetCanonicalKey(el);
                    if (resultDict.ContainsKey(key))
                    {
                        if (overwriteDuplicates)
                        {
                            resultDict[key] = el;
                        }
                    }
                    else
                    {
                        resultDict[key] = el;
                    }
                }
            }

            return resultDict.Values.ToList();
        }
    }
}
