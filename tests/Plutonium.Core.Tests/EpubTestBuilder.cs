using System.IO.Compression;
using System.Text;

namespace Plutonium.Core.Tests;

/// <summary>Builds tiny synthetic EPUB files (EPUB3-nav and EPUB2-NCX flavours) in a temp folder.</summary>
internal static class EpubTestBuilder
{
    public static string CreateEpub3(string directory)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "sample3.epub");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            Write(zip, "mimetype", "application/epub+zip");
            Write(zip, "META-INF/container.xml", """
                <?xml version="1.0" encoding="UTF-8"?>
                <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
                  <rootfiles>
                    <rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/>
                  </rootfiles>
                </container>
                """);
            Write(zip, "OEBPS/content.opf", """
                <?xml version="1.0" encoding="UTF-8"?>
                <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="bookid">
                  <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                    <dc:identifier id="bookid">urn:uuid:test-book-3</dc:identifier>
                    <dc:title>The Sample Book</dc:title>
                    <dc:creator>Ada Tester</dc:creator>
                    <dc:language>en</dc:language>
                    <meta property="dcterms:modified">2024-01-01T00:00:00Z</meta>
                  </metadata>
                  <manifest>
                    <item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/>
                    <item id="cover" href="Images/cover.png" media-type="image/png" properties="cover-image"/>
                    <item id="c1" href="Text/ch1.xhtml" media-type="application/xhtml+xml"/>
                    <item id="c2" href="Text/ch2.xhtml" media-type="application/xhtml+xml"/>
                    <item id="img1" href="Images/pic.png" media-type="image/png"/>
                    <item id="css1" href="Styles/style.css" media-type="text/css"/>
                  </manifest>
                  <spine>
                    <itemref idref="c1"/>
                    <itemref idref="c2"/>
                  </spine>
                </package>
                """);
            Write(zip, "OEBPS/nav.xhtml", """
                <?xml version="1.0" encoding="UTF-8"?>
                <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops">
                <head><title>Contents</title></head>
                <body>
                  <nav epub:type="toc">
                    <ol>
                      <li><a href="Text/ch1.xhtml">Chapter One</a>
                        <ol><li><a href="Text/ch1.xhtml#sec1">Section 1.1</a></li></ol>
                      </li>
                      <li><a href="Text/ch2.xhtml">Chapter Two</a></li>
                    </ol>
                  </nav>
                </body>
                </html>
                """);
            Write(zip, "OEBPS/Text/ch1.xhtml", """
                <?xml version="1.0" encoding="UTF-8"?>
                <html xmlns="http://www.w3.org/1999/xhtml">
                <head><title>Chapter One</title><link rel="stylesheet" href="../Styles/style.css"/></head>
                <body>
                  <h1 id="top">Chapter One</h1>
                  <p id="sec1">The quick brown fox jumps over the lazy dog.</p>
                  <p>Plutonium reads EPUB files. <a href="ch2.xhtml">Next chapter</a></p>
                  <img src="../Images/pic.png" alt="A picture"/>
                </body>
                </html>
                """);
            Write(zip, "OEBPS/Text/ch2.xhtml", """
                <?xml version="1.0" encoding="UTF-8"?>
                <html xmlns="http://www.w3.org/1999/xhtml">
                <head><title>Chapter Two</title></head>
                <body><h1>Chapter Two</h1><p>Another fox appears in the final chapter.</p></body>
                </html>
                """);
            WriteBytes(zip, "OEBPS/Images/pic.png", new byte[] { 1, 2, 3, 4 });
            WriteBytes(zip, "OEBPS/Images/cover.png", new byte[] { 9, 9, 9, 9 });
            Write(zip, "OEBPS/Styles/style.css", "p { background: url(../Images/pic.png); }");
        }
        return path;
    }

    public static string CreateEpub2(string directory)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "sample2.epub");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            Write(zip, "mimetype", "application/epub+zip");
            Write(zip, "META-INF/container.xml", """
                <?xml version="1.0" encoding="UTF-8"?>
                <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
                  <rootfiles>
                    <rootfile full-path="content.opf" media-type="application/oebps-package+xml"/>
                  </rootfiles>
                </container>
                """);
            Write(zip, "content.opf", """
                <?xml version="1.0" encoding="UTF-8"?>
                <package xmlns="http://www.idpf.org/2007/opf" version="2.0" unique-identifier="bookid">
                  <metadata xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:opf="http://www.idpf.org/2007/opf">
                    <dc:identifier id="bookid">urn:uuid:test-book-2</dc:identifier>
                    <dc:title>Old Book</dc:title>
                    <dc:creator>Bob Tester</dc:creator>
                    <dc:language>en</dc:language>
                    <meta name="cover" content="coverimg"/>
                  </metadata>
                  <manifest>
                    <item id="ncx" href="toc.ncx" media-type="application/x-dtbncx+xml"/>
                    <item id="coverimg" href="cover.jpg" media-type="image/jpeg"/>
                    <item id="c1" href="c1.html" media-type="application/xhtml+xml"/>
                  </manifest>
                  <spine toc="ncx">
                    <itemref idref="c1"/>
                  </spine>
                </package>
                """);
            Write(zip, "toc.ncx", """
                <?xml version="1.0" encoding="UTF-8"?>
                <ncx xmlns="http://www.daisy.org/z3986/2005/ncx/" version="2005-1">
                  <navMap>
                    <navPoint id="np1" playOrder="1">
                      <navLabel><text>Opening</text></navLabel>
                      <content src="c1.html#start"/>
                    </navPoint>
                  </navMap>
                </ncx>
                """);
            Write(zip, "c1.html", """
                <html><head><title>Opening</title></head>
                <body><h1 id="start">Opening</h1><p>Hello EPUB2 world.</p></body></html>
                """);
            WriteBytes(zip, "cover.jpg", new byte[] { 7, 7, 7 });
        }
        return path;
    }

    public static string CreateDrmBook(string directory)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "drm.epub");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            Write(zip, "META-INF/encryption.xml", "<encryption/>");
            Write(zip, "META-INF/container.xml", "<container/>");
        }
        return path;
    }

    private static void Write(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name);
        using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
        writer.Write(content);
    }

    private static void WriteBytes(ZipArchive zip, string name, byte[] bytes)
    {
        var entry = zip.CreateEntry(name);
        using var stream = entry.Open();
        stream.Write(bytes, 0, bytes.Length);
    }
}
