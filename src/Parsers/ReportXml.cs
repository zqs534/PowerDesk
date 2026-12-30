using System.IO;
using System.Xml;
using System.Xml.Linq;

namespace PowerDesk.Parsers
{
    // Enforce depth and object count while reading. A character cap alone still
    // permits millions of tiny elements, especially in a compact diagnostic.
    internal static class ReportXml
    {
        internal static XElement Read(TextReader input, long characters)
        {
            XmlReaderSettings settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, CloseInput = false,
                MaxCharactersInDocument = characters, IgnoreComments = true,
                IgnoreProcessingInstructions = true, IgnoreWhitespace = true
            };
            XElement root = null, parent = null;
            int objects = 0;
            using (XmlReader xml = XmlReader.Create(input, settings))
            {
                while (xml.Read())
                {
                    if (xml.Depth > 96 || xml.AttributeCount > 256 ||
                        (objects += 1 + xml.AttributeCount) > 400000) throw new InvalidDataException();
                    if (xml.NodeType == XmlNodeType.Element)
                    {
                        bool empty = xml.IsEmptyElement;
                        XElement node = new XElement(XName.Get(xml.LocalName, xml.NamespaceURI));
                        while (xml.MoveToNextAttribute())
                        {
                            if (xml.NamespaceURI.Length == 0)
                                node.Add(new XAttribute(xml.LocalName, xml.Value));
                        }
                        xml.MoveToElement();
                        if (parent == null) root = node;
                        else parent.Add(node);
                        if (!empty) parent = node;
                    }
                    else if (xml.NodeType == XmlNodeType.EndElement) parent = parent.Parent;
                    else if (parent != null && (xml.NodeType == XmlNodeType.Text || xml.NodeType == XmlNodeType.CDATA ||
                        xml.NodeType == XmlNodeType.SignificantWhitespace))
                        parent.Add(new XText(xml.Value));
                }
            }
            if (root == null || parent != null) throw new InvalidDataException();
            return root;
        }
    }
}
