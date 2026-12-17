using BlazorNative.Browser.JavaScript;
using BlazorNative.Dom;
using BlazorNative.Html;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>
/// A <c>Range</c> or a <c>StaticRange</c> (DOM §5): two boundary points, each a node and an offset into it. A live range is
/// not updated by later mutations of its tree (Tech-Debt W30): one held across a removal can point past its node's end,
/// which the algorithms below clamp.
/// </summary>
public sealed class RangeNative : DomNative
{
    public Node StartContainer, EndContainer;
    public int StartOffset, EndOffset;

    public Node Root => Tree.Root(StartContainer);
    public bool Collapsed => StartContainer == EndContainer && StartOffset == EndOffset;
}

/// <summary>"The position of a boundary point relative to another" (DOM §5.2) and the helpers the range algorithms share.</summary>
internal static class BoundaryPoints
{
    /// <summary>-1, 0 or 1 as (<paramref name="a"/>, <paramref name="ao"/>) is before, equal to or after (<paramref name="b"/>, <paramref name="bo"/>); both in one tree.</summary>
    public static int Compare(Node a, int ao, Node b, int bo)
    {
        if (a == b)
            return ao.CompareTo(bo) switch { < 0 => -1, > 0 => 1, _ => 0 };
        if (Following(a, b))
            return -Compare(b, bo, a, ao);
        if (Tree.IsInclusiveAncestor(a, b))
        {
            Node child = b;
            while (child.Parent != a)
                child = child.Parent;
            if (Tree.Index(child) < ao)
                return 1;
        }
        return -1;
    }

    /// <summary>Whether <paramref name="a"/> follows <paramref name="b"/> in tree order.</summary>
    public static bool Following(Node a, Node b)
    {
        if (a == b || Tree.IsInclusiveAncestor(a, b))
            return false;
        if (Tree.IsInclusiveAncestor(b, a))
            return true;
        var ancestorsOfA = new List<Node>();
        for (Node n = a; n != null; n = n.Parent)
            ancestorsOfA.Add(n);
        Node bChild = b, common = null;
        for (Node n = b; n != null; bChild = n, n = n.Parent)
        {
            int at = ancestorsOfA.IndexOf(n);
            if (at > 0)
            {
                common = n;
                Node aChild = ancestorsOfA[at - 1];
                return Tree.Index(aChild) > Tree.Index(bChild);
            }
        }
        return common != null;
    }

    public static Node Child(ParentNode parent, int index)
    {
        Node c = parent.FirstChild;
        for (int i = 0; i < index && c != null; i++)
            c = c.NextSibling;
        return c;
    }

    /// <summary>"Contained" (§5.5): (node, 0) after the start and (node, its length) before the end.</summary>
    public static bool Contains(RangeNative r, Node node)
        => Tree.Root(node) == r.Root && Compare(node, 0, r.StartContainer, r.StartOffset) > 0 && Compare(node, Tree.Length(node), r.EndContainer, r.EndOffset) < 0;

    public static bool PartiallyContains(RangeNative r, Node node)
        => Tree.IsInclusiveAncestor(node, r.StartContainer) != Tree.IsInclusiveAncestor(node, r.EndContainer);
}

public static class AbstractRangeImpl
{
    public static uint get_startOffset(DomRealm dom, RangeNative self) => (uint)self.StartOffset;
    public static uint get_endOffset(DomRealm dom, RangeNative self) => (uint)self.EndOffset;
    public static bool get_collapsed(DomRealm dom, RangeNative self) => self.Collapsed;
}

public static class NodeRangeImpl
{
    public static Node get_startContainer(DomRealm dom, RangeNative self) => self.StartContainer;
    public static Node get_endContainer(DomRealm dom, RangeNative self) => self.EndContainer;
}

public static class StaticRangeImpl
{
    public static RangeNative Construct(DomRealm dom, Dict_StaticRangeInit init)
    {
        if (init.StartContainer is DocumentType || init.EndContainer is DocumentType)
            throw DomError.Make(dom, "InvalidNodeTypeError", "A static range cannot have a doctype as a container.");
        return new RangeNative { StartContainer = init.StartContainer, StartOffset = (int)init.StartOffset, EndContainer = init.EndContainer, EndOffset = (int)init.EndOffset };
    }
}

/// <summary>The live <c>Range</c> (DOM §5.5), and HTML's <c>createContextualFragment</c> and CSSOM View's geometry on it.</summary>
public static class RangeImpl
{
    public static RangeNative Construct(DomRealm dom) => New(dom.CurrentDocument);

    internal static RangeNative New(Document document) => new RangeNative { StartContainer = document, EndContainer = document };

    internal static RangeNative Make(DomRealm dom, RangeNative range) => Host.Make(dom, range, InterfaceIds.Range);

    public static Node get_commonAncestorContainer(DomRealm dom, RangeNative self)
    {
        Node n = self.StartContainer;
        while (!Tree.IsInclusiveAncestor(n, self.EndContainer))
            n = n.Parent;
        return n;
    }

    /// <summary>"Set the start or end" (§5.5).</summary>
    private static void Set(DomRealm dom, RangeNative r, Node node, uint offset, bool start)
    {
        if (node is DocumentType)
            throw DomError.Make(dom, "InvalidNodeTypeError", "The node is a doctype.");
        if (offset > Tree.Length(node))
            throw DomError.IndexSize(dom, $"There is no child at offset {offset}.");
        int o = (int)offset;
        bool otherTree = Tree.Root(node) != r.Root;
        if (start)
        {
            if (otherTree || BoundaryPoints.Compare(node, o, r.EndContainer, r.EndOffset) > 0)
                (r.EndContainer, r.EndOffset) = (node, o);
            (r.StartContainer, r.StartOffset) = (node, o);
        }
        else
        {
            if (otherTree || BoundaryPoints.Compare(node, o, r.StartContainer, r.StartOffset) < 0)
                (r.StartContainer, r.StartOffset) = (node, o);
            (r.EndContainer, r.EndOffset) = (node, o);
        }
    }

    private static ParentNode ParentOf(DomRealm dom, Node node)
        => node.Parent ?? throw DomError.Make(dom, "InvalidNodeTypeError", "The node has no parent.");

    public static void setStart(DomRealm dom, RangeNative self, Node node, uint offset) => Set(dom, self, node, offset, start: true);
    public static void setEnd(DomRealm dom, RangeNative self, Node node, uint offset) => Set(dom, self, node, offset, start: false);
    public static void setStartBefore(DomRealm dom, RangeNative self, Node node) => Set(dom, self, ParentOf(dom, node), (uint)Tree.Index(node), start: true);
    public static void setStartAfter(DomRealm dom, RangeNative self, Node node) => Set(dom, self, ParentOf(dom, node), (uint)Tree.Index(node) + 1, start: true);
    public static void setEndBefore(DomRealm dom, RangeNative self, Node node) => Set(dom, self, ParentOf(dom, node), (uint)Tree.Index(node), start: false);
    public static void setEndAfter(DomRealm dom, RangeNative self, Node node) => Set(dom, self, ParentOf(dom, node), (uint)Tree.Index(node) + 1, start: false);

    public static void collapse(DomRealm dom, RangeNative self, bool toStart)
    {
        if (toStart)
            (self.EndContainer, self.EndOffset) = (self.StartContainer, self.StartOffset);
        else
            (self.StartContainer, self.StartOffset) = (self.EndContainer, self.EndOffset);
    }

    public static void selectNode(DomRealm dom, RangeNative self, Node node)
    {
        ParentNode parent = ParentOf(dom, node);
        int index = Tree.Index(node);
        (self.StartContainer, self.StartOffset, self.EndContainer, self.EndOffset) = (parent, index, parent, index + 1);
    }

    public static void selectNodeContents(DomRealm dom, RangeNative self, Node node)
    {
        if (node is DocumentType)
            throw DomError.Make(dom, "InvalidNodeTypeError", "The node is a doctype.");
        (self.StartContainer, self.StartOffset, self.EndContainer, self.EndOffset) = (node, 0, node, Tree.Length(node));
    }

    public static short compareBoundaryPoints(DomRealm dom, RangeNative self, ushort how, RangeNative source)
    {
        if (how > 3)
            throw DomError.Make(dom, "NotSupportedError", "The comparison method is not one of the four.");
        if (self.Root != source.Root)
            throw DomError.Make(dom, "WrongDocumentError", "The ranges are in different trees.");
        (Node a, int ao) = how is 0 or 3 ? (self.StartContainer, self.StartOffset) : (self.EndContainer, self.EndOffset);
        (Node b, int bo) = how is 0 or 1 ? (source.StartContainer, source.StartOffset) : (source.EndContainer, source.EndOffset);
        return (short)BoundaryPoints.Compare(a, ao, b, bo);
    }

    public static bool isPointInRange(DomRealm dom, RangeNative self, Node node, uint offset)
    {
        if (Tree.Root(node) != self.Root)
            return false;
        Check(dom, node, offset);
        return BoundaryPoints.Compare(node, (int)offset, self.StartContainer, self.StartOffset) >= 0 && BoundaryPoints.Compare(node, (int)offset, self.EndContainer, self.EndOffset) <= 0;
    }

    public static short comparePoint(DomRealm dom, RangeNative self, Node node, uint offset)
    {
        if (Tree.Root(node) != self.Root)
            throw DomError.Make(dom, "WrongDocumentError", "The node is in another tree.");
        Check(dom, node, offset);
        if (BoundaryPoints.Compare(node, (int)offset, self.StartContainer, self.StartOffset) < 0)
            return -1;
        return BoundaryPoints.Compare(node, (int)offset, self.EndContainer, self.EndOffset) > 0 ? (short)1 : (short)0;
    }

    private static void Check(DomRealm dom, Node node, uint offset)
    {
        if (node is DocumentType)
            throw DomError.Make(dom, "InvalidNodeTypeError", "The node is a doctype.");
        if (offset > Tree.Length(node))
            throw DomError.IndexSize(dom, $"There is no child at offset {offset}.");
    }

    public static bool intersectsNode(DomRealm dom, RangeNative self, Node node)
    {
        if (Tree.Root(node) != self.Root)
            return false;
        if (node.Parent is not { } parent)
            return true;
        int offset = Tree.Index(node);
        return BoundaryPoints.Compare(parent, offset, self.EndContainer, self.EndOffset) < 0 && BoundaryPoints.Compare(parent, offset + 1, self.StartContainer, self.StartOffset) > 0;
    }

    public static RangeNative cloneRange(DomRealm dom, RangeNative self)
        => new RangeNative { StartContainer = self.StartContainer, StartOffset = self.StartOffset, EndContainer = self.EndContainer, EndOffset = self.EndOffset };

    public static void detach(DomRealm dom, RangeNative self)
    {
    }

    /// <summary>The range's stringifier (§5.5): the text of the text nodes it contains or partly contains.</summary>
    public static string toString(DomRealm dom, RangeNative self)
    {
        if (self.StartContainer == self.EndContainer && self.StartContainer is TextNode only)
            return Slice(only.Data, self.StartOffset, self.EndOffset);
        var s = new System.Text.StringBuilder();
        if (self.StartContainer is TextNode first)
            s.Append(Slice(first.Data, self.StartOffset, first.Data.Length));
        foreach (Node n in Tree.Descendants(self.Root))
        {
            if (n is TextNode t && BoundaryPoints.Contains(self, t))
                s.Append(t.Data);
        }
        if (self.EndContainer is TextNode last)
            s.Append(Slice(last.Data, 0, self.EndOffset));
        return s.ToString();
    }

    private static string Slice(string data, int from, int to)
    {
        from = Math.Clamp(from, 0, data.Length);
        to = Math.Clamp(to, from, data.Length);
        return data[from..to];
    }

    public static void deleteContents(DomRealm dom, RangeNative self) => Process(dom, self, Mode.Delete);
    public static DocumentFragment extractContents(DomRealm dom, RangeNative self) => Process(dom, self, Mode.Extract);
    public static DocumentFragment cloneContents(DomRealm dom, RangeNative self) => Process(dom, self, Mode.Clone);

    private enum Mode
    {
        Delete,
        Extract,
        Clone,
    }

    /// <summary>"Extract" and "clone the contents" of a range, and "delete the contents" (DOM §5.5), as one walk.</summary>
    private static DocumentFragment Process(DomRealm dom, RangeNative r, Mode mode)
    {
        Document document = r.StartContainer as Document ?? r.StartContainer.Document;
        DocumentFragment fragment = mode == Mode.Delete ? null : document.CreateDocumentFragment();
        if (r.Collapsed)
            return fragment;
        Node startNode = r.StartContainer, endNode = r.EndContainer;
        int startOffset = r.StartOffset, endOffset = r.EndOffset;
        if (startNode == endNode && Tree.IsCharacterData(startNode))
        {
            string data = CharacterDataImpl.Data(startNode);
            if (mode != Mode.Delete)
                fragment.InsertBefore(CloneData(startNode, Slice(data, startOffset, endOffset)), null);
            if (mode != Mode.Clone)
                CharacterDataImpl.Replace(startNode, startOffset, endOffset - startOffset, "");
            return fragment;
        }
        Node common = get_commonAncestorContainer(dom, r);
        Node firstPartial = !Tree.IsInclusiveAncestor(startNode, endNode) ? ChildContaining(common, startNode) : null;
        Node lastPartial = !Tree.IsInclusiveAncestor(endNode, startNode) ? ChildContaining(common, endNode) : null;
        var contained = new List<Node>();
        for (Node c = (common as ParentNode)?.FirstChild; c != null; c = c.NextSibling)
        {
            if (BoundaryPoints.Contains(r, c))
                contained.Add(c);
        }
        if (mode != Mode.Clone && contained.Any(c => c is DocumentType))
            throw DomError.HierarchyRequest(dom, "The range contains a doctype.");
        (Node newNode, int newOffset) = (startNode, startOffset);
        if (mode != Mode.Clone && !Tree.IsInclusiveAncestor(startNode, endNode))
        {
            Node reference = startNode;
            while (reference.Parent != null && !Tree.IsInclusiveAncestor(reference.Parent, endNode))
                reference = reference.Parent;
            (newNode, newOffset) = (reference.Parent, Tree.Index(reference) + 1);
        }
        if (firstPartial != null)
        {
            if (Tree.IsCharacterData(firstPartial))
            {
                string data = CharacterDataImpl.Data(firstPartial);
                if (mode != Mode.Delete)
                    fragment.InsertBefore(CloneData(firstPartial, Slice(data, startOffset, data.Length)), null);
                if (mode != Mode.Clone)
                    CharacterDataImpl.Replace(firstPartial, startOffset, data.Length - startOffset, "");
            }
            else
            {
                Node clone = mode == Mode.Delete ? null : NodeImpl.cloneNode(dom, firstPartial, false);
                if (clone != null)
                    fragment.InsertBefore(clone, null);
                var sub = new RangeNative { StartContainer = startNode, StartOffset = startOffset, EndContainer = firstPartial, EndOffset = Tree.Length(firstPartial) };
                DocumentFragment inner = Process(dom, sub, mode);
                if (clone is ParentNode cp && inner != null)
                    Tree.Insert(cp, inner, null);
            }
        }
        foreach (Node c in contained)
        {
            if (mode == Mode.Clone)
                fragment.InsertBefore(NodeImpl.cloneNode(dom, c, true), null);
            else if (mode == Mode.Extract)
                Tree.Insert(fragment, c, null);
            else
                Tree.Remove(c);
        }
        if (lastPartial != null)
        {
            if (Tree.IsCharacterData(lastPartial))
            {
                if (mode != Mode.Delete)
                    fragment.InsertBefore(CloneData(lastPartial, Slice(CharacterDataImpl.Data(lastPartial), 0, endOffset)), null);
                if (mode != Mode.Clone)
                    CharacterDataImpl.Replace(lastPartial, 0, endOffset, "");
            }
            else
            {
                Node clone = mode == Mode.Delete ? null : NodeImpl.cloneNode(dom, lastPartial, false);
                if (clone != null)
                    fragment.InsertBefore(clone, null);
                var sub = new RangeNative { StartContainer = lastPartial, StartOffset = 0, EndContainer = endNode, EndOffset = endOffset };
                DocumentFragment inner = Process(dom, sub, mode);
                if (clone is ParentNode cp && inner != null)
                    Tree.Insert(cp, inner, null);
            }
        }
        if (mode != Mode.Clone)
            (r.StartContainer, r.StartOffset, r.EndContainer, r.EndOffset) = (newNode, newOffset, newNode, newOffset);
        return fragment;
    }

    private static Node ChildContaining(Node common, Node node)
    {
        Node n = node;
        while (n.Parent != common)
            n = n.Parent;
        return n;
    }

    private static Node CloneData(Node node, string data) => node is Comment ? node.Document.CreateComment(data) : node.Document.CreateText(data);

    /// <summary>"Insert" a node at a range's start (§5.5).</summary>
    public static void insertNode(DomRealm dom, RangeNative self, Node node)
    {
        Node start = self.StartContainer;
        if (start is Comment || start is TextNode && start.Parent == null || start == node)
            throw DomError.HierarchyRequest(dom, "The node cannot be inserted at the range's start.");
        Node reference = start is TextNode ? start : BoundaryPoints.Child((ParentNode)start, self.StartOffset);
        ParentNode parent = reference == null ? (ParentNode)start : reference.Parent;
        Tree.EnsureValid(dom, node, parent, reference, replacing: false);
        if (start is TextNode text)
        {
            reference = TextImpl.splitText(dom, text, (uint)Math.Min(self.StartOffset, text.Data.Length));
            if (self.EndContainer == text && self.EndOffset > text.Data.Length)
                (self.EndContainer, self.EndOffset) = (reference, self.EndOffset - text.Data.Length);
        }
        if (node == reference)
            reference = reference.NextSibling;
        node.Parent?.RemoveChild(node);
        int newOffset = reference == null ? Tree.Length(parent) : Tree.Index(reference);
        newOffset += node is DocumentFragment ? Tree.Length(node) : 1;
        Tree.Insert(parent, node, reference);
        if (self.Collapsed)
            (self.EndContainer, self.EndOffset) = (parent, newOffset);
    }

    public static void surroundContents(DomRealm dom, RangeNative self, Node newParent)
    {
        // The partially contained nodes are the inclusive ancestors of one boundary's container but not the other's.
        foreach (Node boundary in (Node[])[self.StartContainer, self.EndContainer])
        {
            for (Node n = boundary; n != null; n = n.Parent)
            {
                if (n is not TextNode && BoundaryPoints.PartiallyContains(self, n))
                    throw DomError.InvalidState(dom, "The range partially contains a node that is not text.");
            }
        }
        if (newParent is Document or DocumentType or DocumentFragment)
            throw DomError.Make(dom, "InvalidNodeTypeError", "The new parent cannot be a document, doctype or fragment.");
        DocumentFragment fragment = extractContents(dom, self);
        if (newParent is ParentNode p)
            Tree.ReplaceAll(null, p);
        insertNode(dom, self, newParent);
        Tree.Insert((ParentNode)newParent, fragment, null);
        selectNode(dom, self, newParent);
    }

    /// <summary>HTML's <c>createContextualFragment</c> (§8.5): the markup parsed with the range's start element (or its parent) as context.</summary>
    public static DocumentFragment createContextualFragment(DomRealm dom, RangeNative self, string fragment)
    {
        Node start = self.StartContainer;
        Element context = start switch
        {
            Element e => e,
            TextNode or Comment => start.Parent as Element,
            _ => null,
        };
        Document document = start as Document ?? start.Document;
        if (context == null || context.Tag == KnownAtoms.Html && context.Namespace == ElementNamespace.Html)
            context = document.CreateElement(KnownAtoms.Body);
        Element parsed = HtmlParser.ParseFragment(fragment, context);
        DocumentFragment result = document.CreateDocumentFragment();
        while (parsed.FirstChild is { } child)
            result.InsertBefore(child, null);
        return result;
    }

    public static DomRectListNative getClientRects(DomRealm dom, RangeNative self)
        => get_commonAncestorContainer(dom, self) is Element e ? Geometry.ClientRects(dom, e) : Geometry.ClientRects(dom, (self.StartContainer.Parent as Element)!);

    public static DomRectNative getBoundingClientRect(DomRealm dom, RangeNative self)
    {
        Node common = get_commonAncestorContainer(dom, self);
        return Geometry.BoundingClientRect(dom, common as Element ?? common.Parent as Element ?? common.Document.DocumentElement);
    }
}

/// <summary>
/// A document's <c>Selection</c> (Selection API §2) as script sees it: at most one range, set by script; the person's
/// selection in a text control or the page is the engine's and does not show here (Tech-Debt W30).
/// </summary>
public sealed class SelectionNative : DomNative
{
    public RangeNative Range;
    public bool Backward;

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Document, SelectionNative> Selections = new System.Runtime.CompilerServices.ConditionalWeakTable<Document, SelectionNative>();

    public static SelectionNative Of(DomRealm dom, Document document)
        => Selections.GetValue(document, _ => Host.Make(dom, new SelectionNative(), InterfaceIds.Selection));
}

public static class SelectionImpl
{
    private static Node Anchor(SelectionNative s) => s.Range == null ? null : s.Backward ? s.Range.EndContainer : s.Range.StartContainer;
    private static int AnchorOffset(SelectionNative s) => s.Range == null ? 0 : s.Backward ? s.Range.EndOffset : s.Range.StartOffset;
    private static Node Focus(SelectionNative s) => s.Range == null ? null : s.Backward ? s.Range.StartContainer : s.Range.EndContainer;
    private static int FocusOffset(SelectionNative s) => s.Range == null ? 0 : s.Backward ? s.Range.StartOffset : s.Range.EndOffset;

    public static Node get_anchorNode(DomRealm dom, SelectionNative self) => Anchor(self);
    public static uint get_anchorOffset(DomRealm dom, SelectionNative self) => (uint)AnchorOffset(self);
    public static Node get_focusNode(DomRealm dom, SelectionNative self) => Focus(self);
    public static uint get_focusOffset(DomRealm dom, SelectionNative self) => (uint)FocusOffset(self);
    public static bool get_isCollapsed(DomRealm dom, SelectionNative self) => self.Range == null || self.Range.Collapsed;
    public static uint get_rangeCount(DomRealm dom, SelectionNative self) => self.Range == null ? 0u : 1u;
    public static string get_type(DomRealm dom, SelectionNative self) => self.Range == null ? "None" : self.Range.Collapsed ? "Caret" : "Range";
    public static string get_direction(DomRealm dom, SelectionNative self) => self.Range == null || self.Range.Collapsed ? "none" : self.Backward ? "backward" : "forward";

    public static RangeNative getRangeAt(DomRealm dom, SelectionNative self, uint index)
        => index == 0 && self.Range != null ? self.Range : throw DomError.IndexSize(dom, $"There is no range at index {index}.");

    public static void addRange(DomRealm dom, SelectionNative self, RangeNative range)
    {
        if (self.Range == null && range.Root is Document)
            (self.Range, self.Backward) = (range.Wrapper == null ? RangeImpl.Make(dom, range) : range, false);
    }

    public static void removeRange(DomRealm dom, SelectionNative self, RangeNative range)
    {
        if (range != self.Range)
            throw DomError.NotFound(dom, "The range is not the selection's.");
        self.Range = null;
    }

    public static void removeAllRanges(DomRealm dom, SelectionNative self) => self.Range = null;
    public static void empty(DomRealm dom, SelectionNative self) => self.Range = null;

    public static void collapse(DomRealm dom, SelectionNative self, Node node, uint offset)
    {
        if (node == null)
        {
            self.Range = null;
            return;
        }
        RangeNative r = RangeImpl.Make(dom, RangeImpl.New(node as Document ?? node.Document));
        RangeImpl.setStart(dom, r, node, offset);
        RangeImpl.collapse(dom, r, true);
        (self.Range, self.Backward) = (r, false);
    }

    public static void setPosition(DomRealm dom, SelectionNative self, Node node, uint offset) => collapse(dom, self, node, offset);

    public static void collapseToStart(DomRealm dom, SelectionNative self)
    {
        if (self.Range == null)
            throw DomError.InvalidState(dom, "The selection is empty.");
        collapse(dom, self, self.Range.StartContainer, (uint)self.Range.StartOffset);
    }

    public static void collapseToEnd(DomRealm dom, SelectionNative self)
    {
        if (self.Range == null)
            throw DomError.InvalidState(dom, "The selection is empty.");
        collapse(dom, self, self.Range.EndContainer, (uint)self.Range.EndOffset);
    }

    public static void extend(DomRealm dom, SelectionNative self, Node node, uint offset)
    {
        if (self.Range == null)
            throw DomError.InvalidState(dom, "The selection is empty.");
        Node anchor = Anchor(self);
        int anchorOffset = AnchorOffset(self);
        setBaseAndExtent(dom, self, anchor, (uint)anchorOffset, node, offset);
    }

    public static void setBaseAndExtent(DomRealm dom, SelectionNative self, Node anchorNode, uint anchorOffset, Node focusNode, uint focusOffset)
    {
        RangeNative r = RangeImpl.Make(dom, RangeImpl.New(anchorNode as Document ?? anchorNode.Document));
        bool backward = Tree.Root(anchorNode) == Tree.Root(focusNode) && BoundaryPoints.Compare(focusNode, (int)focusOffset, anchorNode, (int)anchorOffset) < 0;
        RangeImpl.setStart(dom, r, backward ? focusNode : anchorNode, backward ? focusOffset : anchorOffset);
        RangeImpl.setEnd(dom, r, backward ? anchorNode : focusNode, backward ? anchorOffset : focusOffset);
        (self.Range, self.Backward) = (r, backward);
    }

    public static void selectAllChildren(DomRealm dom, SelectionNative self, Node node)
    {
        RangeNative r = RangeImpl.Make(dom, RangeImpl.New(node as Document ?? node.Document));
        RangeImpl.selectNodeContents(dom, r, node);
        (self.Range, self.Backward) = (r, false);
    }

    public static void deleteFromDocument(DomRealm dom, SelectionNative self)
    {
        if (self.Range != null)
            RangeImpl.deleteContents(dom, self.Range);
    }

    public static bool containsNode(DomRealm dom, SelectionNative self, Node node, bool allowPartialContainment)
    {
        if (self.Range == null || Tree.Root(node) != self.Range.Root)
            return false;
        return allowPartialContainment ? RangeImpl.intersectsNode(dom, self.Range, node) : BoundaryPoints.Contains(self.Range, node);
    }

    public static string toString(DomRealm dom, SelectionNative self) => self.Range == null ? "" : RangeImpl.toString(dom, self.Range);
}
