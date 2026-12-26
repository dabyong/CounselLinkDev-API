using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace CounselLink.Erp.Portal;

internal sealed record PortalGrant(string AccessToken, string RefreshToken, DateTime ExpiresUtc);

internal sealed class PortalTicket
{
    public Guid IssuerSession { get; set; }
    public Guid Account { get; set; }
    public string? Alias { get; set; }
    public bool Student { get; set; }
    public bool Remember { get; set; }
    public DateTime DeadlineUtc { get; set; }
    public DateTime FlowExpiresUtc { get; set; }
    public string? State { get; set; }
    public string? Nonce { get; set; }
    public string? Verifier { get; set; }
    public bool Blocked { get; set; }
    public bool InFlight { get; set; }
    public PortalGrant? Erp { get; set; }
    public PortalGrant? Counseling { get; set; }
}

internal sealed class PortalStore : IDisposable
{
    private readonly string directory;
    private readonly IDataProtector protect;
    private readonly FileStream lease;
    private readonly SemaphoreSlim[] locks = Enumerable.Range(0,256).Select(_ => new SemaphoreSlim(1,1)).ToArray();

    public PortalStore(IConfiguration config, IDataProtectionProvider provider)
    {
        var value = config["Portal:TicketDirectory"];
        if (string.IsNullOrWhiteSpace(value) || !Path.IsPathFullyQualified(value) || !Directory.Exists(value))
            throw new InvalidOperationException("Protected local portal ticket directory required.");
        directory = Path.GetFullPath(value);
        if (File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException("Portal ticket directory must be local and dedicated.");
        protect = provider.CreateProtector("CounselLink.Phase5E.PortalTickets.v1");
        lease = new FileStream(Path.Combine(directory,"owner.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    }

    internal static string NewHandle() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    internal static bool ValidHandle(string? handle) => handle is { Length: 64 } && handle.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');

    // A public, non-authorizing session generation marker. Never expose the handle, ticket key,
    // issuer session identifier, account UUID or either audience token to JavaScript.
    internal static string BrowserEpoch(string handle) => ValidHandle(handle)
        ? Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes("CounselLink.Guidance.BrowserEpoch.v1:"+handle)))
        : throw new InvalidOperationException("Invalid portal handle.");

    private static string Key(string handle) => ValidHandle(handle)
        ? Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(handle)))
        : throw new InvalidOperationException("Invalid portal handle.");

    internal SemaphoreSlim Lock(string handle) => LockKey(Key(handle));
    internal SemaphoreSlim LockKey(string key) => locks[Convert.FromHexString(key)[0]];

    private string TicketPath(string handle) => Path.Combine(directory,Key(handle)+".ticket");

    internal PortalTicket? Read(string handle) => ReadKey(Key(handle));
    internal IEnumerable<string> Keys() => Directory.EnumerateFiles(directory,"*.ticket")
        .Select(Path.GetFileNameWithoutExtension).OfType<string>().Where(ValidHandle);

    internal PortalTicket? ReadKey(string key)
    {
        var path = Path.Combine(directory,key+".ticket");
        if (!File.Exists(path)) return null;
        return JsonSerializer.Deserialize<PortalTicket>(protect.Unprotect(File.ReadAllBytes(path)))
            ?? throw new CryptographicException("Invalid protected ticket.");
    }

    internal void Write(string handle,PortalTicket ticket)
    {
        var path = TicketPath(handle);
        var temp = path+".new";
        try
        {
            using (var staged = new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None))
            {
                staged.Write(protect.Protect(JsonSerializer.SerializeToUtf8Bytes(ticket)));
                staged.Flush(flushToDisk:true);
            }
            File.Move(temp,path,overwrite:true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal void Delete(string handle) => File.Delete(TicketPath(handle));
    internal void DeleteKey(string key) => File.Delete(Path.Combine(directory,key+".ticket"));

    public void Dispose()
    {
        lease.Dispose();
        foreach (var mutex in locks) mutex.Dispose();
    }
}
