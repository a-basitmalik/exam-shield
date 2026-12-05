using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using ExamShield.Contracts;

namespace ExamShield.Web.Backend;

public static class CredentialWorkbook
{
    private static readonly XNamespace Sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Office = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Package = "http://schemas.openxmlformats.org/package/2006/relationships";

    public static byte[] Create(User user, string password, string origin) =>
        CreateMany([(user, password, "")], origin);

    public static byte[] CreateMany(IReadOnlyList<(User User, string Password, string Subjects)> accounts, string origin)
    {
        using var result = new MemoryStream();
        using (var zip = new ZipArchive(result, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Write(string path, XDocument part)
            {
                using var stream = zip.CreateEntry(path).Open();
                part.Save(stream, SaveOptions.DisableFormatting);
            }

            XNamespace types = "http://schemas.openxmlformats.org/package/2006/content-types";
            Write("[Content_Types].xml", new XDocument(new XElement(types + "Types",
                new XElement(types + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                new XElement(types + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
                new XElement(types + "Override", new XAttribute("PartName", "/xl/workbook.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml")),
                new XElement(types + "Override", new XAttribute("PartName", "/xl/worksheets/sheet1.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml")))));

            XDocument Relationship(string type, string target) => new(new XElement(Package + "Relationships",
                new XElement(Package + "Relationship", new XAttribute("Id", "rId1"), new XAttribute("Type", Office.NamespaceName + "/" + type), new XAttribute("Target", target))));
            Write("_rels/.rels", Relationship("officeDocument", "xl/workbook.xml"));
            Write("xl/_rels/workbook.xml.rels", Relationship("worksheet", "worksheets/sheet1.xml"));
            Write("xl/workbook.xml", new XDocument(new XElement(Sheet + "workbook", new XElement(Sheet + "sheets",
                new XElement(Sheet + "sheet", new XAttribute("name", "Login"), new XAttribute("sheetId", "1"), new XAttribute(Office + "id", "rId1"))))));

            XElement Row(int number, params string[] values) => new(Sheet + "row", new XAttribute("r", number),
                values.Select((value, index) => new XElement(Sheet + "c", new XAttribute("r", $"{(char)('A' + index)}{number}"),
                    new XAttribute("t", "inlineStr"), new XElement(Sheet + "is", new XElement(Sheet + "t", value)))));
            var widths = new[] { 26, 20, 38, 42, 56, 30 };
            Write("xl/worksheets/sheet1.xml", new XDocument(new XElement(Sheet + "worksheet",
                new XElement(Sheet + "cols", widths.Select((width, i) => new XElement(Sheet + "col",
                    new XAttribute("min", i + 1), new XAttribute("max", i + 1), new XAttribute("width", width), new XAttribute("customWidth", 1)))),
                new XElement(Sheet + "sheetData",
                    new[] { Row(1, "Name", "Role", "Login", "Initial password", "Portal", "Subjects") }.Concat(
                        accounts.Select((a, i) => Row(i + 2, a.User.DisplayName, a.User.Role.ToString(), a.User.CandidateNumber ?? a.User.Email, a.Password,
                            origin + (a.User.Role == Role.Student ? "/candidate/" : "/login"), a.Subjects)))))));
        }
        return result.ToArray();
    }
}
