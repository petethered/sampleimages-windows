using System.Text;

namespace Capture.Core.Api;

/// <summary>Builds a multipart/form-data body, laid out exactly as the Mac's (API.md §5.1).</summary>
public sealed class Multipart(string? boundary = null)
{
    readonly MemoryStream parts = new();

    public string Boundary { get; } = boundary ?? $"capture-{Guid.NewGuid().ToString().ToUpperInvariant()}";
    public string ContentType => $"multipart/form-data; boundary={Boundary}";

    public void AddField(string name, string value)
    {
        Append($"--{Boundary}\r\nContent-Disposition: form-data; name=\"{Quoted(name)}\"\r\n\r\n");
        Append(value);
        Append("\r\n");
    }

    public void AddFile(string name, string filename, string mime, byte[] data)
    {
        Append($"--{Boundary}\r\nContent-Disposition: form-data; name=\"{Quoted(name)}\"; filename=\"{Quoted(filename)}\"\r\n");
        Append($"Content-Type: {mime}\r\n\r\n");
        parts.Write(data);
        Append("\r\n");
    }

    public byte[] Body() => [.. parts.ToArray(), .. Encoding.UTF8.GetBytes($"--{Boundary}--\r\n")];

    void Append(string s) => parts.Write(Encoding.UTF8.GetBytes(s));

    /// <summary>Percent-encodes the characters that would break out of a quoted header value.</summary>
    static string Quoted(string s) => s.Replace("\"", "%22").Replace("\r", "%0D").Replace("\n", "%0A");
}
