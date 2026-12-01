using System.Text;
using System.Xml;

namespace Wheelhouse.Core;

/// A minimal XML DOM, enough for SVG.
///
/// Parsing is deliberately conservative: namespaces are not processed (so <c>xlink:href</c> works
/// even when the prefix is never declared, and <c>svg:path</c> becomes <c>path</c>), nothing outside
/// the document is ever loaded (no external DTDs or entities, no network), and entity expansion is
/// capped so "billion laughs" files fail instead of exhausting memory. Entities declared inside the
/// document itself are expanded, as older Illustrator files rely on them.
internal sealed class XmlTreeNode
{
    /// Element name without namespace prefix, or <c>"#text"</c> for character data.
    public string Name { get; }
    public IReadOnlyDictionary<string, string> Attributes { get; }
    public List<XmlTreeNode> Children { get; } = [];
    /// Character data of a <c>"#text"</c> node.
    public string Text { get; private set; } = "";
    public XmlTreeNode? Parent { get; private set; }

    static readonly IReadOnlyDictionary<string, string> NoAttributes = new Dictionary<string, string>();

    public XmlTreeNode(string name, IReadOnlyDictionary<string, string> attributes)
    {
        Name = name;
        Attributes = attributes;
    }

    public string? this[string key] => Attributes.TryGetValue(key, out var value) ? value : null;

    /// Every descendant element with the given name, in document order.
    public List<XmlTreeNode> Descendants(string name)
    {
        var result = new List<XmlTreeNode>();
        foreach (var node in PreOrder(includeSelf: false))
        {
            if (node.Name == name) result.Add(node);
        }
        return result;
    }

    /// Visits this node and every descendant in document order.
    public void Walk(Action<XmlTreeNode> visit)
    {
        foreach (var node in PreOrder(includeSelf: true)) visit(node);
    }

    /// Text of this node and all descendants, in document order.
    public string AllText
    {
        get
        {
            if (Name == "#text") return Text;
            var sb = new StringBuilder();
            foreach (var node in PreOrder(includeSelf: false))
            {
                if (node.Name == "#text") sb.Append(node.Text);
            }
            return sb.ToString();
        }
    }

    /// Child elements, excluding character data.
    public IEnumerable<XmlTreeNode> ElementChildren => Children.Where(c => c.Name != "#text");

    /// Iterative pre-order traversal, so very deeply nested files can't overflow the stack.
    IEnumerable<XmlTreeNode> PreOrder(bool includeSelf)
    {
        var stack = new Stack<XmlTreeNode>();
        if (includeSelf) stack.Push(this);
        else for (int i = Children.Count - 1; i >= 0; i--) stack.Push(Children[i]);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            yield return node;
            for (int i = node.Children.Count - 1; i >= 0; i--) stack.Push(node.Children[i]);
        }
    }

    /// Parses a document and returns its root element.
    /// Throws <see cref="SvgImportException"/> (<see cref="SvgImportErrorKind.MalformedXml"/>) for anything
    /// that isn't well-formed XML.
    public static XmlTreeNode Parse(byte[] data)
    {
        try
        {
            return Build(data);
        }
        catch (XmlException e)
        {
            throw SvgImportException.MalformedXml(e.Message);
        }
        catch (DecoderFallbackException e)
        {
            throw SvgImportException.MalformedXml(e.Message);
        }
    }

    static XmlTreeNode Build(byte[] data)
    {
        using var stream = new MemoryStream(data, writable: false);
        using var reader = new XmlTextReader(stream)
        {
            Namespaces = false,
            // Internal DTD subsets are read so their entities expand; with no resolver nothing
            // external (DTD files, SYSTEM entities, URLs) is ever opened. XmlTextReader caps the
            // characters produced by entity expansion (10 million), which stops entity bombs.
            DtdProcessing = DtdProcessing.Parse,
            XmlResolver = null,
            EntityHandling = EntityHandling.ExpandEntities,
            WhitespaceHandling = WhitespaceHandling.All,
            Normalization = true,
        };

        XmlTreeNode? root = null;
        var stack = new Stack<XmlTreeNode>();

        void AppendText(string text)
        {
            // Character data is kept as "#text" children so mixed content keeps its order.
            if (stack.Count == 0) return;
            var parent = stack.Peek();
            if (parent.Children.Count > 0 && parent.Children[^1] is { Name: "#text" } last)
            {
                last.Text += text;
            }
            else
            {
                parent.Children.Add(new XmlTreeNode("#text", NoAttributes) { Text = text, Parent = parent });
            }
        }

        while (reader.Read())
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Element:
                    {
                        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
                        if (reader.MoveToFirstAttribute())
                        {
                            do { attributes[reader.Name] = reader.Value; } while (reader.MoveToNextAttribute());
                            reader.MoveToElement();
                        }
                        var node = new XmlTreeNode(LocalName(reader.Name), attributes);
                        if (stack.Count > 0)
                        {
                            node.Parent = stack.Peek();
                            stack.Peek().Children.Add(node);
                        }
                        else
                        {
                            root = node;
                        }
                        if (!reader.IsEmptyElement) stack.Push(node);
                        break;
                    }
                case XmlNodeType.EndElement:
                    stack.Pop();
                    break;
                case XmlNodeType.Text:
                case XmlNodeType.CDATA:
                case XmlNodeType.Whitespace:
                case XmlNodeType.SignificantWhitespace:
                    AppendText(reader.Value);
                    break;
            }
        }
        return root ?? throw SvgImportException.MalformedXml("The document has no root element.");
    }

    /// Drops a namespace prefix ("svg:path" → "path").
    static string LocalName(string qualified)
    {
        var parts = qualified.Split(':', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 ? parts[^1] : qualified;
    }
}
