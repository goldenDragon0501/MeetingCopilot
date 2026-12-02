using System.Runtime.InteropServices;
using System.Text;

namespace AIVoiceCopilot.Infrastructure.Security;

public static class CredentialNames
{
    /// <summary>Optional key for a self-hosted OpenAI-compatible server (most local servers need none).</summary>
    public const string AiServer = "AIServer";

    /// <summary>Optional Deepgram key for the Flux cloud speech provider (proprietary; off by default).</summary>
    public const string Deepgram = "Deepgram";

    /// <summary>Optional key for the cloud AI provider used for complex questions (off by default).</summary>
    public const string CloudAi = "CloudAI";

    public static string EnvironmentVariable(string name) => name switch
    {
        AiServer => "AIVOICE_SERVER_API_KEY",
        Deepgram => "DEEPGRAM_API_KEY",
        CloudAi => "AIVOICE_CLOUD_API_KEY",
        _ => name.ToUpperInvariant() + "_API_KEY",
    };
}

/// <summary>
/// API keys are stored in Windows Credential Manager (generic credentials, encrypted by Windows per user)
/// under "AIVoiceCopilot:&lt;name&gt;". Environment variables are used as a fallback. Keys are never written to
/// settings files or logs.
/// </summary>
public static class CredentialStore
{
    private const string Prefix = "AIVoiceCopilot:";
    private const int CredTypeGeneric = 1;
    private const int CredPersistLocalMachine = 2;

    public static string? Get(string name)
    {
        var stored = Read(Prefix + name);
        if (!string.IsNullOrEmpty(stored)) return stored;
        var env = Environment.GetEnvironmentVariable(CredentialNames.EnvironmentVariable(name));
        return string.IsNullOrWhiteSpace(env) ? null : env.Trim();
    }

    public static bool HasStored(string name) => !string.IsNullOrEmpty(Read(Prefix + name));

    public static void Set(string name, string secret)
    {
        if (string.IsNullOrWhiteSpace(secret)) { Delete(name); return; }
        var bytes = Encoding.Unicode.GetBytes(secret.Trim());
        var blob = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var cred = new CREDENTIAL
            {
                Type = CredTypeGeneric,
                TargetName = Prefix + name,
                CredentialBlobSize = bytes.Length,
                CredentialBlob = blob,
                Persist = CredPersistLocalMachine,
                UserName = Environment.UserName,
            };
            if (!CredWrite(ref cred, 0))
                throw new InvalidOperationException($"CredWrite failed: {Marshal.GetLastWin32Error()}");
        }
        finally
        {
            Array.Clear(bytes);
            Marshal.FreeHGlobal(blob);
        }
    }

    public static void Delete(string name) => CredDelete(Prefix + name, CredTypeGeneric, 0);

    private static string? Read(string target)
    {
        if (!CredRead(target, CredTypeGeneric, 0, out var ptr)) return null;
        try
        {
            var cred = Marshal.PtrToStructure<CREDENTIAL>(ptr);
            if (cred.CredentialBlob == IntPtr.Zero || cred.CredentialBlobSize == 0) return null;
            return Marshal.PtrToStringUni(cred.CredentialBlob, cred.CredentialBlobSize / 2);
        }
        finally
        {
            CredFree(ptr);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CREDENTIAL
    {
        public int Flags;
        public int Type;
        public string TargetName;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public int CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, int type, int reservedFlag, out IntPtr credentialPtr);

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref CREDENTIAL userCredential, int flags);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, int type, int flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr cred);
}
