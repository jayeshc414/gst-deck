using System.Formats.Asn1;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using GstDeck.Data.Services;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace GstDeck.Web;

/// <summary>The names and network addresses that other PCs can use for this one.</summary>
public sealed partial record OfficeNames(IReadOnlyList<string> Dns, IReadOnlyList<IPAddress> Addresses)
{
    // The authority may sign for these only: private networks, never a public site.
    public static readonly IPNetwork[] Private = [.. new[] { "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "169.254.0.0/16", "100.64.0.0/10", "127.0.0.0/8", "fc00::/7", "::1/128" }.Select(IPNetwork.Parse)];

    public static OfficeNames OfThisPc(string? more)
    {
        var name = Environment.MachineName.ToLowerInvariant(); if (name.EndsWith(".local", StringComparison.Ordinal)) name = name[..^6];
        var props = IPGlobalProperties.GetIPGlobalProperties(); var domain = props.DomainName.ToLowerInvariant();
        IEnumerable<string> all = [name, $"{name}.local", domain.Length > 0 ? $"{name.Split('.')[0]}.{domain}" : "", .. (more ?? "").ToLowerInvariant().Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries), "localhost"];
        var ips = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address).Where(a => a.AddressFamily == AddressFamily.InterNetwork && Private.Any(p => p.Contains(a)));
        return new([.. all.Where(n => DnsName().IsMatch(n)).Distinct()], [.. ips.Distinct().OrderBy(i => i.ToString(), StringComparer.Ordinal), IPAddress.Loopback, IPAddress.IPv6Loopback]);
    }

    [GeneratedRegex(@"^[a-z0-9]([a-z0-9_-]{0,61}[a-z0-9])?(\.[a-z0-9]([a-z0-9_-]{0,61}[a-z0-9])?)*$")] private static partial Regex DnsName();
}

/// <summary>
/// Encrypts the office network with a certificate that the app makes itself, so it works without the internet.
/// Each PC trusts the app's own authority once. The certificate that the authority signs is made again at every start,
/// each month, and when the PC gets another address; nobody notices.
/// </summary>
public sealed class OfficeCertificate(string file, Func<OfficeNames> names, TimeProvider time) : IDisposable
{
    private const string NameConstraints = "2.5.29.30", ServerAuth = "1.3.6.1.5.5.7.3.1";
    private readonly Lock _gate = new();
    private X509Certificate2? _authority, _server; private OfficeNames? _signed; private DateTimeOffset _made;

    /// <summary>What the web server shows to a browser.</summary>
    public X509Certificate2 Server { get { lock (_gate) { Refresh(); return _server!; } } }

    /// <summary>The file that each PC trusts once. It holds no secret.</summary>
    public byte[] Download { get { lock (_gate) return Authority().Export(X509ContentType.Cert); } }

    public string Name { get { lock (_gate) return Authority().GetNameInfo(X509NameType.SimpleName, false); } }
    public DateTime Ends { get { lock (_gate) return Authority().NotAfter.ToUniversalTime(); } }

    /// <summary>The code that Windows and Mac show for the file, in groups that are easy to compare.</summary>
    public string Code(HashAlgorithmName a) { lock (_gate) return string.Join(' ', Authority().GetCertHashString(a).Chunk(4).Select(c => new string(c))); }

    /// <summary>Names of this PC that the authority does not cover, because the PC got them later.</summary>
    public IReadOnlyList<string> NotCovered { get { lock (_gate) { var c = Covered(Authority()); return [.. names().Dns.Where(n => !Covers(c, n))]; } } }

    /// <summary>The names and addresses that work now.</summary>
    public OfficeNames Signed { get { lock (_gate) { Refresh(); return _signed!; } } }

    public bool Covers(string host) { var s = Signed; return s.Dns.Contains(host, StringComparer.OrdinalIgnoreCase) || (IPAddress.TryParse(host.Trim('[', ']'), out var ip) && s.Addresses.Contains(ip)); }

    /// <summary>Makes a new certificate if this PC's addresses changed or the present one is a month old.</summary>
    public void Refresh()
    {
        lock (_gate)
        {
            var a = Authority(); var now = names(); var covered = Covered(a);
            var want = new OfficeNames([.. now.Dns.Where(n => Covers(covered, n))], now.Addresses);
            if (_server is not null && time.GetUtcNow() - _made < TimeSpan.FromDays(30) && _signed!.Dns.SequenceEqual(want.Dns) && _signed.Addresses.SequenceEqual(want.Addresses)) return;
            // The one before stays usable for connections that are just starting; it is cleaned up when nothing holds it.
            (_server, _signed, _made) = (Sign(a, want), want, time.GetUtcNow());
        }
    }

    /// <summary>A new authority. Every other PC has to trust the new file.</summary>
    public void Renew() { lock (_gate) { (_authority, _server) = (null, null); File.Delete(file); Refresh(); } }

    private X509Certificate2 Authority()
    {
        if (_authority is not null && _authority.NotAfter > time.GetLocalNow().DateTime.AddDays(1)) return _authority;
        if (File.Exists(file))
        {
            try { _authority = X509CertificateLoader.LoadPkcs12FromFile(file, null, X509KeyStorageFlags.Exportable); }
            catch (CryptographicException) { File.Move(file, file + ".damaged", true); _authority = null; }
            if (_authority is not null && _authority.NotAfter > time.GetLocalNow().DateTime.AddDays(1)) return _authority;
        }
        return _authority = MakeAuthority();
    }

    private X509Certificate2 MakeAuthority()
    {
        var pc = names(); var now = time.GetUtcNow();
        using var key = RSA.Create(3072);
        var r = new CertificateRequest(new X500DistinguishedName($"CN=GST Deck on {pc.Dns[0]} ({now.LocalDateTime:yyyy-MM-dd HH.mm})"), key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        r.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        r.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        r.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new(ServerAuth)], false));
        r.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(r.PublicKey, false));
        r.CertificateExtensions.Add(new X509Extension(NameConstraints, OnlyFor(pc.Dns), true));
        using var made = r.CreateSelfSigned(now.AddDays(-1), now.AddYears(10));
        var pfx = made.Export(X509ContentType.Pfx);
        // The key can make certificates that the office PCs trust, so only this user may read it.
        var o = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write }; if (!OperatingSystem.IsWindows()) o.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using (var f = new FileStream(file, o)) f.Write(pfx);
        return X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.Exportable);
    }

    private X509Certificate2 Sign(X509Certificate2 authority, OfficeNames pc)
    {
        var now = time.GetUtcNow(); var end = now.AddDays(365); if (end > authority.NotAfter) end = authority.NotAfter;
        using var key = RSA.Create(2048);
        var r = new CertificateRequest($"CN={(pc.Dns.Count > 0 ? pc.Dns[0] : "GST Deck")}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder(); foreach (var n in pc.Dns) san.AddDnsName(n); foreach (var i in pc.Addresses) san.AddIpAddress(i);
        r.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        r.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        r.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new(ServerAuth)], false));
        r.CertificateExtensions.Add(san.Build());
        r.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(authority, true, false));
        using var signed = r.Create(authority, now.AddDays(-1) < authority.NotBefore ? authority.NotBefore : now.AddDays(-1), end, RandomNumberGenerator.GetBytes(16));
        using var full = signed.CopyWithPrivateKey(key);
        return X509CertificateLoader.LoadPkcs12(full.Export(X509ContentType.Pfx), null); // Windows cannot use a key that was never stored
    }

    /// <summary>The limits written into the authority: these names and private networks, and nothing else.</summary>
    private static byte[] OnlyFor(IEnumerable<string> dns)
    {
        var w = new AsnWriter(AsnEncodingRules.DER);
        using (w.PushSequence()) using (w.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0)))
        {
            foreach (var n in dns) using (w.PushSequence()) w.WriteCharacterString(UniversalTagNumber.IA5String, n, new Asn1Tag(TagClass.ContextSpecific, 2));
            foreach (var p in OfficeNames.Private)
            {
                var a = p.BaseAddress.GetAddressBytes(); var mask = Enumerable.Range(0, a.Length).Select(i => (byte)(0xFF00 >> Math.Clamp(p.PrefixLength - i * 8, 0, 8))).ToArray();
                using (w.PushSequence()) w.WriteOctetString([.. a, .. mask], new Asn1Tag(TagClass.ContextSpecific, 7));
            }
        }
        return w.Encode();
    }

    private static List<string> Covered(X509Certificate2 authority)
    {
        var found = new List<string>(); if (authority.Extensions[NameConstraints] is not { } x) return found;
        var trees = new AsnReader(x.RawData, AsnEncodingRules.DER).ReadSequence().ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0));
        while (trees.HasData) { var t = trees.ReadSequence(); if (t.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 2))) found.Add(t.ReadCharacterString(UniversalTagNumber.IA5String, new Asn1Tag(TagClass.ContextSpecific, 2))); }
        return found;
    }
    private static bool Covers(List<string> limits, string name) => limits.Any(l => name == l || name.EndsWith("." + l, StringComparison.Ordinal));

    public void Dispose() { _authority?.Dispose(); _server?.Dispose(); }
}

/// <summary>Marks what may go over plain HTTP to another PC: the set-up page and what it needs. Nothing on it is private.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class OpenOverHttpAttribute : Attribute;

/// <summary>Which addresses other PCs use, and which requests may come in without encryption.</summary>
public sealed class OfficeNetwork(IServer server, OfficeCertificate certificate)
{
    private BindingAddress[] Listening => [.. (server.Features.Get<IServerAddressesFeature>()?.Addresses ?? []).Select(BindingAddress.Parse)];
    public int? SecurePort => Listening.FirstOrDefault(a => a.Scheme == "https")?.Port;
    public int? PlainPort => Listening.FirstOrDefault(a => a.Scheme == "http")?.Port;

    /// <summary>True only for a browser on the office PC itself. Its requests never touch the network.</summary>
    public static bool IsThisPc(HttpContext c) => c.Connection.RemoteIpAddress is { } ip && IPAddress.IsLoopback(ip) && c.Request.Host.Host is "localhost" or "127.0.0.1" or "[::1]"
        // A tunnel or proxy on this PC would make strangers look local.
        && !c.Request.Headers.ContainsKey("X-Forwarded-For") && !c.Request.Headers.ContainsKey("Forwarded");

    /// <summary>Lets encrypted requests and this PC through. Another PC on plain HTTP gets only the set-up page, so no password can go unencrypted.</summary>
    public async Task GuardAsync(HttpContext c, RequestDelegate next)
    {
        if (c.Request.IsHttps || IsThisPc(c) || c.GetEndpoint()?.Metadata.GetMetadata<OpenOverHttpAttribute>() is not null) { await next(c); return; }
        if (HttpMethods.IsGet(c.Request.Method) && !Path.HasExtension(c.Request.Path) && !c.Request.Path.StartsWithSegments("/_blazor") && !c.Request.Path.StartsWithSegments("/api")) { c.Response.Redirect("/connect?to=" + Uri.EscapeDataString(c.Request.PathBase + c.Request.Path + c.Request.QueryString)); return; }
        c.Response.StatusCode = StatusCodes.Status403Forbidden;
        await c.Response.WriteAsync("This address is not encrypted. Open the https address of GST Deck.");
    }

    /// <summary>The encrypted address for a PC that came in with this host name. Null if the app does not listen on one.</summary>
    public string? SecureAddress(string host) => SecurePort is { } p ? $"https://{(certificate.Covers(host) ? host : Preferred())}:{p}" : null;

    /// <summary>The names and network addresses that work on other PCs, the PC's own name first.</summary>
    public IReadOnlyList<string> Hosts() { var n = certificate.Signed; return [.. n.Dns.Where(d => d != "localhost"), .. n.Addresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a)).Select(a => a.ToString())]; }
    private string Preferred() => Hosts().FirstOrDefault() ?? "localhost";
}

/// <summary>Keeps the certificate fresh while the app runs, also when the office router gives the PC another address.</summary>
public sealed class CertificateWatch(OfficeNetwork net, OfficeCertificate certificate, IHostApplicationLifetime life, ILogger<CertificateWatch> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var started = new TaskCompletionSource(); await using var _ = life.ApplicationStarted.Register(() => started.TrySetResult());
        try
        {
            await started.Task.WaitAsync(stop);
            if (net.SecurePort is null) return;
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
            do
            {
                try { certificate.Refresh(); }
                catch (Exception e) when (e is CryptographicException or IOException or NetworkInformationException) { log.LogError(e, "The office certificate could not be renewed"); }
            } while (await timer.WaitForNextTickAsync(stop));
        }
        catch (OperationCanceledException) { }
    }
}

public static class OfficeNetworkSetup
{
    public static void AddOfficeNetwork(this WebApplicationBuilder b, DataPaths paths)
    {
        var more = b.Configuration["OfficeNames"];
        b.Services.AddSingleton(new OfficeCertificate(Path.Combine(paths.Root, "https", "authority.pfx"), () => OfficeNames.OfThisPc(more), TimeProvider.System)).AddSingleton<OfficeNetwork>().AddHostedService<CertificateWatch>();
        b.WebHost.ConfigureKestrel(k => k.ConfigureHttpsDefaults(h => h.ServerCertificateSelector = (_, _) => k.ApplicationServices.GetRequiredService<OfficeCertificate>().Server));
    }
}
