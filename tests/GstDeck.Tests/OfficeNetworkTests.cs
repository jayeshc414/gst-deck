using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using GstDeck.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace GstDeck.Tests;

public sealed class OfficeCertificateTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("gstdeck-https").FullName;
    private OfficeNames _pc = new(["office-pc", "office-pc.local", "localhost"], [IPAddress.Parse("192.168.1.20"), IPAddress.Loopback, IPAddress.IPv6Loopback]);
    private readonly Clock _time = new();
    private sealed class Clock : TimeProvider { public DateTimeOffset Now = DateTimeOffset.UtcNow; public override DateTimeOffset GetUtcNow() => Now; }
    private string Path_ => Path.Combine(_folder, "https", "authority.pfx");
    private OfficeCertificate Make() => new(Path_, () => _pc, _time);
    public void Dispose() => Directory.Delete(_folder, true);

    /// <summary>What a PC does that trusts only the downloaded file.</summary>
    private bool Trusts(byte[] file, X509Certificate2 server) => Trusts(file, server, out _);
    private bool Trusts(byte[] file, X509Certificate2 server, out string why)
    {
        using var root = X509CertificateLoader.LoadCertificate(file); using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust; chain.ChainPolicy.CustomTrustStore.Add(root); chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1")); chain.ChainPolicy.VerificationTime = _time.Now.LocalDateTime;
        var ok = chain.Build(server); why = string.Join("; ", chain.ChainStatus.Select(s => $"{s.Status} {s.StatusInformation.Trim()}")); return ok;
    }

    [Fact]
    public void A_pc_that_trusts_the_file_accepts_the_names_and_addresses_of_the_office_pc()
    {
        using var c = Make(); var s = c.Server;
        Assert.True(Trusts(c.Download, s)); Assert.True(s.HasPrivateKey);
        foreach (var h in new[] { "office-pc", "OFFICE-PC", "office-pc.local", "192.168.1.20" }) { Assert.True(s.MatchesHostname(h), h); Assert.True(c.Covers(h), h); }
        Assert.False(s.MatchesHostname("other-pc")); Assert.False(c.Covers("other-pc")); Assert.False(c.Covers("192.168.1.21"));
        using var other = new OfficeCertificate(Path.Combine(_folder, "other.pfx"), () => _pc, _time);
        Assert.False(Trusts(other.Download, s));
        // The download has no private key, and Apple needs at most 825 days.
        using var file = X509CertificateLoader.LoadCertificate(c.Download); Assert.False(file.HasPrivateKey); Assert.True((s.NotAfter - s.NotBefore).TotalDays < 400);
    }

    /// <summary>Someone who steals the authority's key still cannot pretend to be another site.</summary>
    [Theory] [InlineData("www.gst.gov.in", null, false)] [InlineData(null, "8.8.8.8", false)] [InlineData("office-pc", null, true)] [InlineData(null, "10.1.2.3", true)]
    public void The_authority_is_good_only_for_this_pc_and_private_networks(string? name, string? ip, bool ok)
    {
        using var c = Make(); var file = c.Download;
        using var authority = X509CertificateLoader.LoadPkcs12FromFile(Path_, null, X509KeyStorageFlags.Exportable); using var key = RSA.Create(2048);
        // Windows also reads the title as a computer name when no other name is given, so it has to be one that is allowed.
        var r = new CertificateRequest("CN=office-pc", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1); var san = new SubjectAlternativeNameBuilder();
        if (name is not null) san.AddDnsName(name); if (ip is not null) san.AddIpAddress(IPAddress.Parse(ip));
        r.CertificateExtensions.Add(san.Build()); r.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new("1.3.6.1.5.5.7.3.1")], false));
        using var forged = r.Create(authority, _time.Now.AddHours(-1), _time.Now.AddDays(30), [1, 2, 3]);
        Assert.True(ok == Trusts(file, forged, out var why), $"Expected {ok}. {why}");
    }

    [Fact]
    public void A_new_address_or_an_old_certificate_needs_no_new_set_up()
    {
        using var c = Make(); var (first, code) = (c.Server, c.Code(HashAlgorithmName.SHA1));
        Assert.Same(first, c.Server);
        _pc = _pc with { Addresses = [IPAddress.Parse("192.168.1.77"), IPAddress.Loopback, IPAddress.IPv6Loopback] };
        var moved = c.Server; Assert.True(moved.MatchesHostname("192.168.1.77")); Assert.False(moved.MatchesHostname("192.168.1.20"));
        _time.Now = _time.Now.AddDays(31); var later = c.Server; Assert.NotSame(moved, later); Assert.True(later.NotAfter > moved.NotAfter);
        Assert.True(Trusts(c.Download, moved)); Assert.True(Trusts(c.Download, later)); Assert.Equal(code, c.Code(HashAlgorithmName.SHA1));
        using var restarted = Make(); Assert.Equal(code, restarted.Code(HashAlgorithmName.SHA1)); Assert.True(Trusts(c.Download, restarted.Server));
    }

    [Fact]
    public void A_renamed_pc_needs_a_new_file_and_the_app_says_so()
    {
        using var c = Make(); var (_, code) = (c.Server, c.Code(HashAlgorithmName.SHA1)); Assert.Empty(c.NotCovered);
        _pc = _pc with { Dns = ["reception", "reception.local", "localhost"] };
        Assert.Equal(["reception", "reception.local"], c.NotCovered); Assert.False(c.Covers("reception")); Assert.True(c.Covers("192.168.1.20")); Assert.True(Trusts(c.Download, c.Server));
        c.Renew(); Assert.Empty(c.NotCovered); Assert.True(c.Server.MatchesHostname("reception")); Assert.True(Trusts(c.Download, c.Server)); Assert.NotEqual(code, c.Code(HashAlgorithmName.SHA1));
    }

    [Fact]
    public void The_key_file_is_private_and_a_damaged_one_is_replaced()
    {
        string code; using (var c = Make()) { _ = c.Server; code = c.Code(HashAlgorithmName.SHA1); }
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path_));
        File.WriteAllText(Path_, "not a certificate"); using var again = Make();
        Assert.True(Trusts(again.Download, again.Server)); Assert.NotEqual(code, again.Code(HashAlgorithmName.SHA1)); Assert.True(File.Exists(Path_ + ".damaged"));
    }

    [Fact]
    public void Names_of_this_pc_can_be_used_on_a_network()
    {
        var n = OfficeNames.OfThisPc("Ledger-PC.firm.example, bad name!"); Assert.Contains("localhost", n.Dns); Assert.Contains("ledger-pc.firm.example", n.Dns); Assert.DoesNotContain(n.Dns, d => d.Contains('!') || d != d.ToLowerInvariant());
        Assert.All(n.Addresses, a => Assert.Contains(OfficeNames.Private, p => p.Contains(a)));
    }
}

public class OfficeNetworkTests
{
    private static async Task<(int Status, string To, bool Through)> Ask(string method, string path, string host, string from, bool https = false, string? header = null)
    {
        var c = new DefaultHttpContext(); (c.Request.Method, c.Request.Path, c.Request.Host, c.Request.Scheme, c.Connection.RemoteIpAddress) = (method, path, new HostString(host), https ? "https" : "http", IPAddress.Parse(from));
        if (header is not null) c.Request.Headers[header] = "203.0.113.9";
        var through = false; await new OfficeNetwork(null!, null!).GuardAsync(c, _ => { through = true; return Task.CompletedTask; });
        return (c.Response.StatusCode, c.Response.Headers.Location.ToString(), through);
    }

    [Theory] [InlineData("GET", "/login")] [InlineData("POST", "/login")] [InlineData("GET", "/clients")] [InlineData("POST", "/api/upload/1/TallyXml")] [InlineData("GET", "/_blazor")]
    public async Task Only_encrypted_requests_and_the_office_pc_itself_get_in(string method, string path)
    {
        Assert.False((await Ask(method, path, "office-pc:5080", "192.168.1.30")).Through);
        Assert.False((await Ask(method, path, "localhost:5080", "192.168.1.30")).Through);
        Assert.True((await Ask(method, path, "office-pc:5443", "192.168.1.30", https: true)).Through);
        Assert.True((await Ask(method, path, "localhost:5080", "127.0.0.1")).Through); Assert.True((await Ask(method, path, "[::1]:5080", "::1")).Through);
        // A tunnel on the office PC, and a web page that points its own name at this PC, are not the office PC.
        Assert.False((await Ask(method, path, "localhost:5080", "127.0.0.1", header: "X-Forwarded-For")).Through); Assert.False((await Ask(method, path, "strange.example:5080", "127.0.0.1")).Through);
    }

    [Fact]
    public async Task Another_pc_on_http_is_sent_to_the_set_up_page()
    {
        Assert.Equal((302, "/connect?to=%2Fwork%2F1%2Fimport", false), await Ask("GET", "/work/1/import", "office-pc:5080", "192.168.1.30"));
        Assert.Equal((403, "", false), await Ask("POST", "/login", "office-pc:5080", "192.168.1.30"));
        Assert.Equal((403, "", false), await Ask("GET", "/api/token", "office-pc:5080", "192.168.1.30"));
    }

    /// <summary>The real web server, asked by a browser that trusts only the downloaded file.</summary>
    [Fact]
    public async Task Sign_in_works_over_https_with_the_downloaded_certificate()
    {
        await using var app = new TestApp(); app.UseKestrel(k => { k.Listen(IPAddress.Loopback, 0); k.Listen(IPAddress.Loopback, 0, l => l.UseHttps()); }); app.StartServer(); await app.UsersAsync();
        var net = app.Get<OfficeNetwork>(); var (plain, secure) = ($"http://127.0.0.1:{net.PlainPort}", $"https://localhost:{net.SecurePort}");
        using var http = new HttpClient(); var file = await http.GetByteArrayAsync(plain + "/office-certificate.cer");
        await Assert.ThrowsAsync<HttpRequestException>(() => http.GetStringAsync(secure + "/health"));

        using var root = X509CertificateLoader.LoadCertificate(file); var policy = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust, RevocationMode = X509RevocationMode.NoCheck }; policy.CustomTrustStore.Add(root);
        using var trusting = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, SslOptions = new SslClientAuthenticationOptions { CertificateChainPolicy = policy } }) { BaseAddress = new(secure) };
        Assert.Equal("ok", await trusting.GetStringAsync("/health"));
        var signedIn = await TestApp.SignInAsync(trusting, "admin"); var cookie = signedIn.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("gstdeck=", StringComparison.Ordinal));
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase); Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.OK, (await trusting.GetAsync("/clients")).StatusCode);
        Assert.Equal($"https://localhost:{net.SecurePort}", net.SecureAddress("localhost"));
        // A name that the certificate does not cover is replaced by one that works.
        Assert.DoesNotContain("strange", net.SecureAddress("strange.example"));
    }

    [Fact]
    public async Task The_set_up_page_works_before_anyone_signs_in_and_shows_no_code()
    {
        await using var app = new TestApp(); app.UseKestrel(k => { k.Listen(IPAddress.Loopback, 0); k.Listen(IPAddress.Loopback, 0, l => l.UseHttps()); }); app.StartServer();
        var net = app.Get<OfficeNetwork>(); using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        var r = await http.GetAsync($"http://127.0.0.1:{net.PlainPort}/connect?to=//strange.example/x"); var html = await r.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, r.StatusCode); Assert.Contains("Set up this PC, once", html); Assert.DoesNotContain("strange", html); Assert.DoesNotContain("password\"", html);
        Assert.DoesNotContain(app.Get<OfficeCertificate>().Code(HashAlgorithmName.SHA1), html); Assert.Contains($"connect-src 'self' https://127.0.0.1:{net.SecurePort};", r.Headers.GetValues("Content-Security-Policy").Single());
        // Without an encrypted address, other PCs are told why they cannot come in.
        await using var off = new TestApp(); off.UseKestrel(k => k.Listen(IPAddress.Loopback, 0)); off.StartServer();
        Assert.Contains("This address is not encrypted", await http.GetStringAsync($"http://127.0.0.1:{off.Get<OfficeNetwork>().PlainPort}/connect"));
    }
}
