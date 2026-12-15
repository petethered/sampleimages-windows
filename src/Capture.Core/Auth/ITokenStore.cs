namespace Capture.Core.Auth;

/// <summary>The device token's home: Credential Manager on Windows. Never logged.</summary>
public interface ITokenStore
{
    string? Read();
    void Save(string token);
    void Delete();
}
