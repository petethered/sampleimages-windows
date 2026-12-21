using Capture.Core.Auth;

namespace Capture.App.Tests;

public sealed class MemoryTokenStore(string? token = null) : ITokenStore
{
    public string? Token { get; private set; } = token;
    public bool FailSaves { get; set; }
    public string? Read() => Token;
    public void Save(string token)
    {
        if (FailSaves) throw new System.ComponentModel.Win32Exception(5);
        Token = token;
    }
    public void Delete() => Token = null;
}
