using System;
using System.Collections.Generic;
using System.Linq;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Operations;

namespace Synthetic.RevitDOM.Translation
{
    /// <summary>
    /// Implements IPocoIdentityService by executing a 5-step fallback identity resolution strategy
    /// over pure in-memory ObjectModel collections.
    /// </summary>
    public class PocoIdentityService : IPocoIdentityService
    {
        /// <inheritdoc />
        public ElementModel? ResolveElement(ElementIdModel model, IEnumerable<ElementModel> pool, IdentityMatchMode mode = IdentityMatchMode.CrossDocument)
        {
            if (model == null || pool == null) return null;

            List<ElementModel> candidates = pool as List<ElementModel> ?? pool.ToList();
            string normModelUid = GetEffectiveUniqueId(model);
            string normModelName = ElementIdModel.NormalizeToken(model.Name);

            // Step 1: Built-In / Magic ID (< -1, never -1 or 0)
            if (model.Id < -1)
            {
                var builtInMatch = candidates.FirstOrDefault(p => p.Id == model.Id && VerifyAssignableType(p, model.Class));
                if (builtInMatch != null) return builtInMatch;
            }

            // Step 2: UniqueId search (with Type Guard)
            if (normModelUid.Length > 0)
            {
                var uidMatch = candidates.FirstOrDefault(p =>
                {
                    string candUid = ElementIdModel.NormalizeToken(p.UniqueId);
                    return candUid.Length > 0
                        && string.Equals(candUid, normModelUid, StringComparison.OrdinalIgnoreCase)
                        && VerifyAssignableType(p, model.Class);
                });
                if (uidMatch != null) return uidMatch;

                if (mode == IdentityMatchMode.SameDocument)
                {
                    return null;
                }
            }

            // Step 3: Positive Id search (opt-in SameDocument only, never when IsTemplate == true)
            if (mode == IdentityMatchMode.SameDocument && !model.IsTemplate && model.Id > 0)
            {
                var idMatch = candidates.FirstOrDefault(p => p.Id == model.Id && VerifyAssignableType(p, model.Class));
                if (idMatch != null) return idMatch;
            }

            // Step 4: Class / Category / FamilyName + Name match (case-insensitive, trimmed)
            if (normModelName.Length > 0 && !string.IsNullOrWhiteSpace(model.Class))
            {
                var nameMatch = candidates.FirstOrDefault(p =>
                    MatchesScopeGuards(p, model) &&
                    string.Equals(ElementIdModel.NormalizeToken(p.Name), normModelName, StringComparison.OrdinalIgnoreCase));
                if (nameMatch != null) return nameMatch;
            }

            // Step 5: Alias match (within same Class / Category / FamilyName scope)
            if (model.Aliases != null && model.Aliases.Count > 0 && !string.IsNullOrWhiteSpace(model.Class))
            {
                // 5a. Candidate Name matches any alias in model.Aliases
                var aliasToName = candidates.FirstOrDefault(p =>
                    MatchesScopeGuards(p, model) &&
                    ElementIdModel.HasMatchingAlias(model.Aliases, p.Name));
                if (aliasToName != null) return aliasToName;

                // 5b. Candidate Aliases cross-match model.Aliases
                var aliasToAlias = candidates.FirstOrDefault(p =>
                    MatchesScopeGuards(p, model) &&
                    ElementIdModel.HasMatchingAlias(model.Aliases, p.Aliases));
                if (aliasToAlias != null) return aliasToAlias;
            }

            // 5c. Candidate Aliases contain target model.Name
            if (normModelName.Length > 0 && !string.IsNullOrWhiteSpace(model.Class))
            {
                var nameToAlias = candidates.FirstOrDefault(p =>
                    MatchesScopeGuards(p, model) &&
                    ElementIdModel.HasMatchingAlias(p.Aliases, normModelName));
                if (nameToAlias != null) return nameToAlias;
            }

            return null;
        }

        /// <inheritdoc />
        public IEnumerable<ElementModel> ResolveElements(IEnumerable<ElementIdModel> models, IEnumerable<ElementModel> pool, IdentityMatchMode mode = IdentityMatchMode.CrossDocument)
        {
            if (models == null || pool == null) yield break;

            List<ElementModel> candidates = pool as List<ElementModel> ?? pool.ToList();
            foreach (var model in models)
            {
                var resolved = ResolveElement(model, candidates, mode);
                if (resolved != null)
                {
                    yield return resolved;
                }
            }
        }

        /// <inheritdoc />
        public bool AreSameIdentity(ElementIdModel? a, ElementIdModel? b, IdentityMatchMode mode = IdentityMatchMode.CrossDocument)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;

            // Step 3 Type Guard (exact normalized class equality preserves symmetry and transitivity)
            string classA = StandardTypeMetadataRegistry.NormalizeClassName(a.Class);
            string classB = StandardTypeMetadataRegistry.NormalizeClassName(b.Class);
            if (classA.Length > 0 && classB.Length > 0 && !string.Equals(classA, classB, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            // Step 1: Built-in / Magic ID (< -1, never -1 or 0)
            if (a.Id < -1 && b.Id < -1)
            {
                return a.Id == b.Id;
            }

            // Step 2: UniqueId
            string uidA = GetEffectiveUniqueId(a);
            string uidB = GetEffectiveUniqueId(b);
            if (uidA.Length > 0 && uidB.Length > 0)
            {
                if (string.Equals(uidA, uidB, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (mode == IdentityMatchMode.SameDocument)
                {
                    return false;
                }
            }

            // Step 3: Positive Id (SameDocument only, never when IsTemplate == true)
            if (mode == IdentityMatchMode.SameDocument && !a.IsTemplate && !b.IsTemplate && a.Id > 0 && b.Id > 0)
            {
                if (a.Id == b.Id)
                {
                    return true;
                }
            }

            string nameA = ElementIdModel.NormalizeToken(a.Name);
            string nameB = ElementIdModel.NormalizeToken(b.Name);
            bool aEmpty = uidA.Length == 0 && a.Id >= -1 && nameA.Length == 0 && !HasAnyNonEmptyAlias(a.Aliases);
            bool bEmpty = uidB.Length == 0 && b.Id >= -1 && nameB.Length == 0 && !HasAnyNonEmptyAlias(b.Aliases);
            if (aEmpty && bEmpty)
            {
                return true;
            }

            // Category & FamilyName scope guards for Steps 4 & 5
            string catA = ElementIdModel.NormalizeToken(a.Category);
            string catB = ElementIdModel.NormalizeToken(b.Category);
            if (catA.Length > 0 && catB.Length > 0 && !string.Equals(catA, catB, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string famA = ElementIdModel.NormalizeToken(a.FamilyName);
            string famB = ElementIdModel.NormalizeToken(b.FamilyName);
            if (famA.Length > 0 && famB.Length > 0 && !string.Equals(famA, famB, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            // Step 4: Name match (case-insensitive, trimmed)
            if (nameA.Length > 0 && nameB.Length > 0 && string.Equals(nameA, nameB, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Step 5: Aliases cross-match
            if (ElementIdModel.HasMatchingAlias(b.Aliases, nameA)) return true;
            if (ElementIdModel.HasMatchingAlias(a.Aliases, nameB)) return true;
            if (ElementIdModel.HasMatchingAlias(a.Aliases, b.Aliases)) return true;

            return false;
        }

        /// <inheritdoc />
        public bool AreSameIdentity(ElementModel? a, ElementModel? b, IdentityMatchMode mode = IdentityMatchMode.CrossDocument)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            if (a.ElementId == null || b.ElementId == null) return false;
            return AreSameIdentity(a.ElementId, b.ElementId, mode);
        }

        /// <inheritdoc />
        public bool AreSameIdentity(ElementIdModel? a, ElementModel? b, IdentityMatchMode mode = IdentityMatchMode.CrossDocument)
        {
            if (a == null && b == null) return true;
            if (a == null || b == null || b.ElementId == null) return false;
            return AreSameIdentity(a, b.ElementId, mode);
        }

        /// <inheritdoc />
        public bool AreSameIdentity(ElementModel? a, ElementIdModel? b, IdentityMatchMode mode = IdentityMatchMode.CrossDocument)
        {
            if (a == null && b == null) return true;
            if (a == null || b == null || a.ElementId == null) return false;
            return AreSameIdentity(a.ElementId, b, mode);
        }

        private static string GetEffectiveUniqueId(ElementIdModel model)
        {
            if (model.IsTemplate && !IsSharedParameterClass(model.Class))
            {
                return string.Empty;
            }

            return ElementIdModel.NormalizeToken(model.UniqueId);
        }

        private static bool IsSharedParameterClass(string? className)
        {
            return string.Equals(
                StandardTypeMetadataRegistry.NormalizeClassName(className),
                "Autodesk.Revit.DB.SharedParameterElement",
                StringComparison.OrdinalIgnoreCase);
        }

        private static bool HasAnyNonEmptyAlias(IEnumerable<string>? aliases)
        {
            if (aliases == null) return false;
            foreach (string alias in aliases)
            {
                if (ElementIdModel.NormalizeToken(alias).Length > 0) return true;
            }
            return false;
        }

        private static bool MatchesScopeGuards(ElementModel candidate, ElementIdModel reference)
        {
            if (!VerifyAssignableType(candidate, reference.Class))
            {
                return false;
            }

            string refCat = ElementIdModel.NormalizeToken(reference.Category);
            string candCat = ElementIdModel.NormalizeToken(candidate.Category);
            if (refCat.Length > 0 && candCat.Length > 0 && !string.Equals(refCat, candCat, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string refFam = ElementIdModel.NormalizeToken(reference.FamilyName);
            if (refFam.Length > 0)
            {
                string candFam = candidate is ElementTypeModel et && !string.IsNullOrWhiteSpace(et.FamilyName)
                    ? ElementIdModel.NormalizeToken(et.FamilyName)
                    : ElementIdModel.NormalizeToken(candidate.ElementId?.FamilyName);

                if (candFam.Length == 0 || !string.Equals(refFam, candFam, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool VerifyAssignableType(ElementModel poco, string expectedClass)
        {
            if (string.IsNullOrWhiteSpace(expectedClass)) return true;
            if (string.IsNullOrWhiteSpace(poco.Class)) return true;

            return StandardTypeMetadataRegistry.IsClassAssignableFrom(expectedClass, poco.Class);
        }
    }
}
