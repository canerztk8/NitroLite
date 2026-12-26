using System.Management;

namespace NitroLite.Windows.Core.Hardware;

/// <summary>The rows of a WMI query, with the searcher, the result set and every row released behind the caller.</summary>
/// <remarks>
/// Connecting, asking and fetching all happen inside the caller's loop, so anything WMI throws reaches the caller's own
/// catch. Leaving the loop early releases everything too. A row is only valid for its own turn.
/// </remarks>
internal static class WmiRows
{
    /// <summary>Rows from the default namespace.</summary>
    public static IEnumerable<ManagementObject> Query(string query) => Read(new ManagementObjectSearcher(query));

    public static IEnumerable<ManagementObject> Query(string scope, string query) =>
        Read(new ManagementObjectSearcher(scope, query));

    public static IEnumerable<ManagementObject> Query(string scope, string query, System.Management.EnumerationOptions options) =>
        Read(new ManagementObjectSearcher(scope, query, options));

    private static IEnumerable<ManagementObject> Read(ManagementObjectSearcher searcher)
    {
        using (searcher)
        {
            using var rows = searcher.Get();
            foreach (ManagementObject row in rows)
            {
                using (row) yield return row;
            }
        }
    }
}
