using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Capture.Core.Auth;

namespace Capture.App.Platform;

/// <summary>
/// The device token in Windows Credential Manager: a generic credential, target
/// <c>com.meezer.capturesampleimages</c>, user <c>deviceToken</c>, kept for this user on this PC.
/// </summary>
public sealed partial class CredentialTokenStore(string target = "com.meezer.capturesampleimages") : ITokenStore
{
    const string UserName = "deviceToken";
    const uint CredTypeGeneric = 1;
    const uint CredPersistLocalMachine = 2;
    const int ErrorNotFound = 1168;

    public string Target { get; } = target;

    public string? Read()
    {
        if (!CredRead(Target, CredTypeGeneric, 0, out var ptr))
        {
            var error = Marshal.GetLastPInvokeError();
            if (error != ErrorNotFound) Capture.Core.Log.Warn("Credential Manager read failed: {E}", error);
            return null;
        }
        try
        {
            var cred = Marshal.PtrToStructure<Credential>(ptr);
            if (cred.CredentialBlobSize == 0 || cred.CredentialBlob == 0) return null;
            var bytes = new byte[cred.CredentialBlobSize];
            Marshal.Copy(cred.CredentialBlob, bytes, 0, bytes.Length);
            return Encoding.UTF8.GetString(bytes);
        }
        finally { CredFree(ptr); }
    }

    /// <exception cref="Win32Exception">Credential Manager refused the write.</exception>
    public void Save(string token)
    {
        var blob = Encoding.UTF8.GetBytes(token);
        var targetPtr = Marshal.StringToHGlobalUni(Target);
        var userPtr = Marshal.StringToHGlobalUni(UserName);
        var blobPtr = Marshal.AllocHGlobal(blob.Length);
        try
        {
            Marshal.Copy(blob, 0, blobPtr, blob.Length);
            var cred = new Credential
            {
                Type = CredTypeGeneric,
                TargetName = targetPtr,
                CredentialBlobSize = (uint)blob.Length,
                CredentialBlob = blobPtr,
                Persist = CredPersistLocalMachine,
                UserName = userPtr,
            };
            if (!CredWrite(cred, 0)) throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
        finally
        {
            // Don't leave the token in freed memory.
            for (var i = 0; i < blob.Length; i++) Marshal.WriteByte(blobPtr, i, 0);
            Marshal.FreeHGlobal(blobPtr);
            Marshal.FreeHGlobal(userPtr);
            Marshal.FreeHGlobal(targetPtr);
            Array.Clear(blob);
        }
    }

    public void Delete()
    {
        if (!CredDelete(Target, CredTypeGeneric, 0) && Marshal.GetLastPInvokeError() is var e and not ErrorNotFound)
            Capture.Core.Log.Warn("Credential Manager delete failed: {E}", e);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Credential
    {
        public uint Flags;
        public uint Type;
        public nint TargetName;
        public nint Comment;
        public long LastWritten;
        public uint CredentialBlobSize;
        public nint CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public nint Attributes;
        public nint TargetAlias;
        public nint UserName;
    }

    [LibraryImport("advapi32.dll", EntryPoint = "CredWriteW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredWrite(in Credential credential, uint flags);

    [LibraryImport("advapi32.dll", EntryPoint = "CredReadW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredRead(string target, uint type, uint flags, out nint credential);

    [LibraryImport("advapi32.dll", EntryPoint = "CredDeleteW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredDelete(string target, uint type, uint flags);

    [LibraryImport("advapi32.dll")]
    private static partial void CredFree(nint buffer);
}
