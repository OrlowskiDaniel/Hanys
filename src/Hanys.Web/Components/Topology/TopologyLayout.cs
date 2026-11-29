using Hanys.Contracts.Responses;

namespace Hanys.Web.Components.Topology;

/// <summary>A node with its position, in diagram pixels (top-left corner).</summary>
internal sealed record PlacedNode(TopologyNodeResponse Node, double X, double Y, int Depth)
{
    public double CenterX => X + TopologyLayout.NodeWidth / 2;
}

/// <summary>
/// A simple tidy-tree layout: hosts on top, what runs on them below. Leaves are placed left to
/// right; a parent is centred over its children. Deterministic (same topology, same picture) and
/// independent of rendering, so it's unit-tested on its own.
/// </summary>
internal sealed record TopologyLayout(IReadOnlyList<PlacedNode> Nodes, double Width, double Height)
{
    public const double NodeWidth = 184, NodeHeight = 58, HorizontalGap = 22, VerticalGap = 72, Padding = 20;

    public PlacedNode? Find(string slug) => Nodes.FirstOrDefault(placed => placed.Node.Slug == slug);

    public static TopologyLayout Compute(IReadOnlyList<TopologyNodeResponse> nodes)
    {
        var bySlug = nodes.ToDictionary(node => node.Slug, StringComparer.Ordinal);
        var children = nodes
            .Where(node => node.ParentSlug is { } parent && bySlug.ContainsKey(parent))
            .GroupBy(node => node.ParentSlug!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => Ordered(group).ToList(), StringComparer.Ordinal);
        // Roots: real roots, plus nodes whose parent isn't visible (e.g. a private host).
        var roots = Ordered(nodes.Where(node => node.ParentSlug is null || !bySlug.ContainsKey(node.ParentSlug)));

        var placed = new List<PlacedNode>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var nextLeafX = Padding;

        foreach (var root in roots)
        {
            Place(root, 0);
        }

        var depth = placed.Count == 0 ? 0 : placed.Max(p => p.Depth);
        var width = placed.Count == 0 ? 0 : placed.Max(p => p.X) + NodeWidth + Padding;
        var height = placed.Count == 0 ? 0 : (depth + 1) * (NodeHeight + VerticalGap) - VerticalGap + 2 * Padding;
        return new TopologyLayout(placed, width, height);

        double Place(TopologyNodeResponse node, int level)
        {
            // A visited set guards against cycles: bad data must not hang the page.
            if (!visited.Add(node.Slug))
            {
                return nextLeafX;
            }

            var kids = children.GetValueOrDefault(node.Slug, []).Where(kid => !visited.Contains(kid.Slug)).ToList();
            double x;
            if (kids.Count == 0)
            {
                x = nextLeafX;
                nextLeafX += NodeWidth + HorizontalGap;
            }
            else
            {
                var xs = kids.Select(kid => Place(kid, level + 1)).ToList();
                x = (xs.Min() + xs.Max()) / 2;
            }

            placed.Add(new PlacedNode(node, x, Padding + level * (NodeHeight + VerticalGap), level));
            return x;
        }
    }

    private static IEnumerable<TopologyNodeResponse> Ordered(IEnumerable<TopologyNodeResponse> nodes) =>
        nodes.OrderBy(node => node.Kind == "Host" ? 0 : 1).ThenBy(node => node.Name, StringComparer.OrdinalIgnoreCase);
}
