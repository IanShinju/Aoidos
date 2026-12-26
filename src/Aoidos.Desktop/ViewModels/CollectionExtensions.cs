using System.Collections.ObjectModel;

namespace Aoidos.Desktop.ViewModels;

internal static class CollectionExtensions
{
    /// <summary>Turns the list into <paramref name="next"/> touching only what changed, so nothing on screen blinks.</summary>
    public static void SyncTo<T>(this ObservableCollection<T> list, IReadOnlyList<T> next) where T : class
    {
        var kept = new HashSet<T>(next);
        for (int i = list.Count - 1; i >= 0; i--)
        {
            if (!kept.Contains(list[i]))
                list.RemoveAt(i);
        }

        for (int i = 0; i < next.Count; i++)
        {
            if (i < list.Count && ReferenceEquals(list[i], next[i]))
                continue;

            var current = list.IndexOf(next[i]);
            if (current >= 0)
                list.Move(current, i);
            else
                list.Insert(i, next[i]);
        }
    }
}
