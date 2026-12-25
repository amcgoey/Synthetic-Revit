using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace Synthetic.RevitDOM.Models
{
    /// <summary>
    /// Captures output telemetry and metrics for element reference redirection operations performed by <see cref="Operations.AliasSwapEngine"/>.
    /// </summary>
    public class RedirectionResultModel
    {
        /// <summary>
        /// Default maximum number of <see cref="RedirectionItemStatus.Swapped"/> audit entries retained in <see cref="Items"/>.
        /// </summary>
        public const int DefaultMaxItems = 5000;

        private int _recordedSwappedItemCount;

        /// <summary>
        /// Gets or sets the count of unique element instances modified during reference redirection.
        /// </summary>
        public int InstancesCount { get; set; }

        /// <summary>
        /// Gets or sets the count of writeable ElementId parameters swapped.
        /// </summary>
        public int ParametersCount { get; set; }

        /// <summary>
        /// Gets or sets the count of category default style references (Material, Line patterns) swapped.
        /// </summary>
        public int CategoryStylesCount { get; set; }

        /// <summary>
        /// Gets or sets the count of compound structure layer references (MaterialId, DeckProfileId) swapped.
        /// </summary>
        public int CompoundStructureLayersCount { get; set; }

        /// <summary>
        /// Gets or sets the count of view category graphic override pattern references swapped.
        /// </summary>
        public int ViewGraphicOverridesCount { get; set; }

        /// <summary>
        /// Gets or sets per-phase redirection counts and durations across all 6 redirection phases.
        /// </summary>
        [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
        public List<RedirectionPhaseMetric> PhaseMetrics { get; set; } = CreateDefaultPhaseMetrics();

        /// <summary>
        /// Gets or sets the total elapsed duration across all redirection phases.
        /// </summary>
        public TimeSpan TotalDuration { get; set; }

        /// <summary>
        /// Gets or sets the bounded itemized audit entries.
        /// <see cref="RedirectionItemStatus.Swapped"/> entries are retained up to <c>maxItems</c> when <see cref="RedirectionDetailLevel.Itemized"/> is requested;
        /// <see cref="RedirectionItemStatus.Warning"/> and <see cref="RedirectionItemStatus.Failed"/> entries are always retained.
        /// Ignored during JSON serialization to keep result payloads compact.
        /// </summary>
        [JsonIgnore]
        public List<RedirectionAuditItem> Items { get; set; } = new List<RedirectionAuditItem>();

        /// <summary>
        /// Gets or sets the count of <see cref="RedirectionItemStatus.Swapped"/> audit entries omitted because <see cref="Items"/> reached <c>maxItems</c>.
        /// </summary>
        public int TruncatedItemCount { get; set; }

        /// <summary>
        /// Gets or sets the list of warning messages logged during redirection.
        /// </summary>
        public List<string> Warnings { get; set; } = new List<string>();

        /// <summary>
        /// Gets or sets the list of error messages logged during redirection.
        /// </summary>
        public List<string> Errors { get; set; } = new List<string>();

        /// <summary>
        /// Gets the total count of element references swapped across all non-instance categories.
        /// </summary>
        public int TotalSwappedCount => ParametersCount + CategoryStylesCount + CompoundStructureLayersCount + ViewGraphicOverridesCount;

        /// <summary>
        /// Gets the combined count of instance remappings and all non-instance reference swaps.
        /// </summary>
        public int TotalRedirectsCount => InstancesCount + TotalSwappedCount;

        /// <summary>
        /// Records an audit entry according to <paramref name="detailLevel"/> and <paramref name="maxItems"/>.
        /// <see cref="RedirectionItemStatus.Warning"/> and <see cref="RedirectionItemStatus.Failed"/> entries are always retained.
        /// </summary>
        public void RecordAuditItem(
            RedirectionAuditItem item,
            RedirectionDetailLevel detailLevel,
            int maxItems = DefaultMaxItems)
        {
            if (item == null) throw new ArgumentNullException(nameof(item));
            if (maxItems < 0) throw new ArgumentOutOfRangeException(nameof(maxItems), "maxItems must be non-negative.");

            if (item.Status == RedirectionItemStatus.Warning || item.Status == RedirectionItemStatus.Failed)
            {
                Items.Add(item);
                return;
            }

            if (detailLevel != RedirectionDetailLevel.Itemized)
            {
                return;
            }

            if (_recordedSwappedItemCount < maxItems)
            {
                Items.Add(item);
                _recordedSwappedItemCount++;
            }
            else
            {
                TruncatedItemCount++;
            }
        }

        private static List<RedirectionPhaseMetric> CreateDefaultPhaseMetrics()
        {
            return new List<RedirectionPhaseMetric>(6)
            {
                new RedirectionPhaseMetric { Phase = RedirectionPhase.InstanceAndTypeRemapping },
                new RedirectionPhaseMetric { Phase = RedirectionPhase.Parameters },
                new RedirectionPhaseMetric { Phase = RedirectionPhase.CategoryDefaultStyles },
                new RedirectionPhaseMetric { Phase = RedirectionPhase.CompoundStructures },
                new RedirectionPhaseMetric { Phase = RedirectionPhase.ViewCategoryOverrides },
                new RedirectionPhaseMetric { Phase = RedirectionPhase.ViewFilterAndElementOverrides }
            };
        }
    }
}
