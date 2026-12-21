using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml;
using static FileFluss.Core.Localization;
namespace FileFluss.App.Views.Preview;

internal static class SafeArchivePreview
{
    // Bounded metadata or plain text only. Never extract paths, render active XHTML,
    // execute macros or resolve external XML entities.
    public static string? Read(string path)
    {
        var ext=Path.GetExtension(path).ToLowerInvariant();
        if(ext==".fb2")
        {
            using var stream=File.OpenRead(path);
            if(stream.Length>8*1024*1024)return null;
            return PlainXml(stream,4000);
        }
        if(ext is not (".zip" or ".epub" or ".odt" or ".ods" or ".odp" or ".docx" or ".xlsx" or ".pptx" or ".fbz"))return null;
        using var file=File.OpenRead(path);
        if(file.Length>256L*1024*1024)return null;
        using var zip=new ZipArchive(file,ZipArchiveMode.Read,false);
        var entries=zip.Entries;
        if(ext is ".epub" or ".fbz" or ".odt" or ".ods" or ".odp" or ".docx")
        {
            var book=entries.Take(2000).FirstOrDefault(e=>ext switch{
                ".epub"=>e.FullName.EndsWith(".xhtml",StringComparison.OrdinalIgnoreCase)||e.FullName.EndsWith(".html",StringComparison.OrdinalIgnoreCase),
                ".fbz"=>e.FullName.EndsWith(".fb2",StringComparison.OrdinalIgnoreCase),
                ".docx"=>e.FullName=="word/document.xml",
                _=>e.FullName=="content.xml"});
            if(book is not null&&book.Length<=2*1024*1024)
            {
                try{using var input=book.Open();var text=PlainXml(input,4000);if(!string.IsNullOrWhiteSpace(text))return text;}catch(XmlException){}
            }
        }
        var result=new StringBuilder();result.AppendLine(L("Archive contents"));
        foreach(var e in entries.Take(500))result.Append(e.FullName.Length>300?e.FullName[..300]+"…":e.FullName).Append("  ·  ").AppendLine(Core.Formatting.ByteFormatter.Format(e.Length));
        if(entries.Count>500)result.AppendLine("…");
        return result.ToString();
    }
    private static string PlainXml(Stream stream,int max)
    {
        var sb=new StringBuilder();
        using var reader=XmlReader.Create(stream,new XmlReaderSettings{DtdProcessing=DtdProcessing.Ignore,XmlResolver=null,MaxCharactersInDocument=2*1024*1024,MaxCharactersFromEntities=0,IgnoreComments=true,IgnoreProcessingInstructions=true});
        while(reader.Read()&&sb.Length<max)
        {
            if(reader.NodeType==XmlNodeType.Element&&reader.LocalName is "script" or "style"){reader.Skip();continue;}
            if(reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA)
            {
                string text=reader.Value;sb.Append(text.AsSpan(0,Math.Min(text.Length,max-sb.Length)));sb.Append(' ');
            }
            else if(reader.NodeType==XmlNodeType.EndElement&&reader.LocalName is "p" or "paragraph" or "h1" or "h2" or "title")sb.AppendLine();
        }
        return sb.ToString();
    }
}
