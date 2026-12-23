using System;
using System.Collections.Generic;
using System.Linq;
using RouterPilot.Models;

namespace RouterPilot.Services;

/// <summary>Reuses unchanged blocked-service view models across AdGuard refreshes.</summary>
public static class BlockedServiceCatalogueReconciler
{
    public static IReadOnlyList<BlockedServiceItem> Reconcile(
        IReadOnlyList<BlockedServiceItem> current,
        IEnumerable<BlockedServiceItem> incoming,
        ISet<string> enabledIds,
        out bool collectionChanged,
        out bool stateChanged)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(incoming);
        ArgumentNullException.ThrowIfNull(enabledIds);

        BlockedServiceItem[] definitions = incoming is IReadOnlyList<BlockedServiceItem> list && IsOrdered(list)
            ? list.ToArray()
            : incoming.OrderBy(service => service.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(service => service.Id, StringComparer.OrdinalIgnoreCase).ToArray();
        Dictionary<string, BlockedServiceItem> currentById = current
            .GroupBy(service => service.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        List<BlockedServiceItem> reconciled = new(definitions.Length);
        stateChanged = false;

        foreach (BlockedServiceItem definition in definitions)
        {
            bool blocked = enabledIds.Contains(definition.Id);
            BlockedServiceItem service = currentById.TryGetValue(definition.Id, out BlockedServiceItem? existing) &&
                HasSameMetadata(existing, definition)
                    ? existing
                    : new BlockedServiceItem
                    {
                        Id = definition.Id,
                        Name = definition.Name,
                        Category = definition.Category,
                        IconSvg = definition.IconSvg,
                        GroupId = definition.GroupId
                    };
            stateChanged |= service.IsBlocked != blocked || service.SavedIsBlocked != blocked;
            service.IsBlocked = blocked;
            service.SavedIsBlocked = blocked;
            reconciled.Add(service);
        }

        collectionChanged = current.Count != reconciled.Count ||
            current.Where((item, index) => index >= reconciled.Count || !ReferenceEquals(item, reconciled[index])).Any();
        return reconciled;
    }

    public static bool HasSameMetadata(BlockedServiceItem left, BlockedServiceItem right) =>
        string.Equals(left.Id, right.Id, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(left.Name, right.Name, StringComparison.Ordinal) &&
        string.Equals(left.Category, right.Category, StringComparison.Ordinal) &&
        string.Equals(left.IconSvg, right.IconSvg, StringComparison.Ordinal) &&
        string.Equals(left.GroupId, right.GroupId, StringComparison.Ordinal);

    public static bool HasSameCatalogue(IReadOnlyList<BlockedServiceItem> current, IReadOnlyList<BlockedServiceItem> incoming)
    {
        if (current.Count != incoming.Count) return false;
        for (int index = 0; index < current.Count; index++)
            if (!HasSameMetadata(current[index], incoming[index])) return false;
        return true;
    }

    private static bool IsOrdered(IReadOnlyList<BlockedServiceItem> items)
    {
        for (int index = 1; index < items.Count; index++)
        {
            int byName = StringComparer.OrdinalIgnoreCase.Compare(items[index - 1].Name, items[index].Name);
            if (byName > 0 || byName == 0 && StringComparer.OrdinalIgnoreCase.Compare(items[index - 1].Id, items[index].Id) > 0)
                return false;
        }
        return true;
    }
}
