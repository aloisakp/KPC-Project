using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace KpcLauncher.Core;

public sealed record TesterSession(string SteamId, string Token, string Server);
public sealed record SignedRelease(string Payload, string Signature);
public sealed record TesterToolFile(string Path, string Sha256, long Bytes);
public sealed record TesterPackage(string Kind, string File, string Sha256, long Bytes, TesterToolFile[]? Files);
public sealed record TesterRelease(int Schema, string ReleaseId, string MergeVersion, string RuntimeVersion,
    string MinLauncherVersion, TesterPackage[] Packages, int CharacterTransferVersion = 0, int PublicExportVersion = 0);
public sealed record CharacterCreationStatus(string SchemaVersion, string State, string? DraftUid);
public sealed record AccountDeletionStatus(string SchemaVersion, string State);
public sealed record PlayerAccess(string? Schema, bool Playtest, string? Tier)
{
    /// <summary>A permanent tester code. With the playtest off the server calls every account "team", which says nothing.</summary>
    public bool IsTeam => Schema?.StartsWith("kp-player-access/", StringComparison.Ordinal) == true && Playtest && Tier == "team";
}
public sealed record TesterStatus(bool Tester, string SteamId, SignedRelease? Release);
public sealed class TesterException(string message) : Exception(message);

public sealed class TesterClient : IDisposable
{
    public static string Server => LauncherEnvironment.IsTestServer ? LauncherEnvironment.TestServer :
        LauncherConfig.HasDevelopmentRoot && RelayDevelopment.SplitServer
        ? "https://127.0.0.1:11107" : LauncherEnvironment.LiveServer;
    internal const string CertificateSha256 = "3630195B7FD5C1E7A60080B367D82DA922288B38E2975C4C81E774A03460E389";
    internal static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static string SessionFile => Path.Combine(LauncherConfig.AppDataDir, "tester-session.dat");
    private readonly HttpClient http;
    public TesterSession? Session { get; private set; }
    public TesterClient()
    {
        http = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            ServerCertificateCustomValidationCallback = (_, cert, _, _) => CertificateMatches(cert),
        }) { Timeout = TimeSpan.FromMinutes(10) };
        Session = LoadSession();
    }
    internal TesterClient(HttpClient testHttp,TesterSession? testSession) {http=testHttp;Session=testSession;}
    internal static bool CertificateMatches(X509Certificate2? certificate) => certificate is not null &&
        CryptographicOperations.FixedTimeEquals(SHA256.HashData(certificate.RawData), Convert.FromHexString(CertificateSha256));
    private static TesterSession? LoadSession()
    {
        try
        {
            var plain = SecretStore.Read(SessionFile);
            if (plain is null) return null;
            try
            {
                var saved = JsonSerializer.Deserialize<TesterSession>(plain, Json);
                saved = MigrateSession(saved);
                if (saved is not null && ValidSession(saved)) return saved;
                // Do not retain or forward sessions bound to an obsolete endpoint.
                SecretStore.Delete(SessionFile);
                return null;
            }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException) { return null; }
    }
    internal static bool ValidSession(TesterSession value) => value.Server == Server &&
        ulong.TryParse(value.SteamId, out var id) && SteamOpenId.IsIndividualId(id) &&
        System.Text.RegularExpressions.Regex.IsMatch(value.Token, "^[A-Za-z0-9_-]{43}$");
    internal static TesterSession? MigrateSession(TesterSession? saved)
    {
        // Only this same pinned operator's old public route can migrate. Never
        // forward an arbitrary endpoint's credentials to the new service.
        if(saved?.Server=="https://178.104.156.210:11006" && Server=="https://178.104.156.210:11109")
            return saved with {Server=Server};
        return saved;
    }
    public void Forget()
    {
        Session = null;
        SecretStore.Delete(SessionFile);
    }
    public async Task<ulong> SignInAsync(IReporter reporter, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(5)); ct = timeout.Token;
        var verifier = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+','-').Replace('/','_');
        string? challenge = null;
        TesterSession? established = null;
        reporter.Step("Verify Steam account with the server");
        var id = await SteamOpenId.AuthenticateAsync(url => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(), http, ct,
            async returnTo =>
            {
                var result = await SendAsync<JsonElement>(HttpMethod.Post, "/auth/start", new
                {
                    returnTo, verifierHash = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).ToLowerInvariant(),
                }, ct, authenticate: false);
                challenge = result.GetProperty("challengeId").GetString();
                var login = result.GetProperty("loginUrl").GetString()!;
                if (!Uri.TryCreate(login, UriKind.Absolute, out var uri) || uri.GetLeftPart(UriPartial.Path) != SteamOpenId.Endpoint)
                    throw new TesterException("The server returned an unexpected Steam sign-in address.");
                return login;
            },
            async assertion =>
            {
                var result = await SendAsync<JsonElement>(HttpMethod.Post, "/auth/complete", new { challengeId = challenge, verifier, assertion }, ct, authenticate: false);
                established = new TesterSession(result.GetProperty("steamId").GetString()!,result.GetProperty("token").GetString()!,Server);
                if (!ValidSession(established)) throw new TesterException("The server returned an invalid account session.");
                return ulong.Parse(established.SteamId);
            }).ConfigureAwait(false);
        Session = established ?? throw new TesterException("Steam sign-in did not finish.");
        Directory.CreateDirectory(LauncherConfig.AppDataDir);
        var plain = JsonSerializer.SerializeToUtf8Bytes(Session, Json);
        try
        {
            SecretStore.Write(SessionFile, plain);
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
        return id;
    }
    public Task<TesterStatus> StatusAsync(CancellationToken ct) => SendAsync<TesterStatus>(HttpMethod.Get,"/status",null,ct);
    /// <summary>Asked only for the server switch: a refusal never signs the player out (/status decides that), and a slow
    /// answer holds up neither the start nor Play.</summary>
    public async Task<PlayerAccess> PlayerAccessAsync(CancellationToken ct)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);limit.CancelAfter(AccessTimeout);
        using var request=Request(HttpMethod.Get,"/auth/player/access",null,true,playerControl:true);
        using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,limit.Token).ConfigureAwait(false);
        if(!response.IsSuccessStatusCode)throw new TesterException($"The server did not say which code this account has ({(int)response.StatusCode}).");
        var bytes=await ReadLimitedAsync(response,256*1024,limit.Token).ConfigureAwait(false);
        return JsonSerializer.Deserialize<PlayerAccess>(bytes,Json) ?? throw new TesterException("The tester server returned an empty response.");
    }
    internal static TimeSpan AccessTimeout {get;set;}=TimeSpan.FromSeconds(5);
    public Task<SignedRelease> ExportReleaseAsync(CancellationToken ct) =>
        SendAsync<SignedRelease>(HttpMethod.Get,"/character-export/release",null,ct,authenticate:false);
    public Task<JsonElement> RedeemAsync(string code, CancellationToken ct) => SendAsync<JsonElement>(HttpMethod.Post,"/redeem",new {code},ct);
    public Task<JsonElement> LaunchAsync(TesterRelease release, CancellationToken ct) => SendAsync<JsonElement>(HttpMethod.Post,"/launch",
        new {release.ReleaseId,release.MergeVersion,release.RuntimeVersion},ct);
    public Task<CharacterCreationStatus> CharacterCreationAsync(CancellationToken ct) =>
        SendAsync<CharacterCreationStatus>(HttpMethod.Get,"/auth/player/character-creation",null,ct,playerControl:true);
    public Task<CharacterCreationStatus> ImportCharacterAsync(JsonElement exported,CancellationToken ct) =>
        SendAsync<CharacterCreationStatus>(HttpMethod.Post,"/auth/player/character-creation/import",exported,ct,playerControl:true);
    public async Task DeleteAccountAsync(CancellationToken ct)
    {
        using var request=Request(HttpMethod.Post,"/auth/player/account/delete",new {confirmation="DELETE"},true,playerControl:true);
        using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
        var bytes=await ReadLimitedAsync(response,4096,ct).ConfigureAwait(false);
        try
        {
            if(response.StatusCode==HttpStatusCode.Conflict)
            {
                using var problem=JsonDocument.Parse(bytes);
                if(problem.RootElement.TryGetProperty("code",out var code)&&code.GetString()=="account_in_use")
                    throw new TesterException("Close KurtzPel before deleting your account, then try again.");
                throw new TesterException("Account deletion could not complete. Please try again.");
            }
            await CheckAsync(response).ConfigureAwait(false);
            ValidateDeletion(JsonSerializer.Deserialize<AccountDeletionStatus>(bytes,Json));
        }
        finally {CryptographicOperations.ZeroMemory(bytes);}
    }
    internal static void ValidateDeletion(AccountDeletionStatus? result)
    {
        if(result?.SchemaVersion!="kp-account-deletion/v1"||result.State!="empty")
            throw new TesterException("The server did not confirm account deletion.");
    }
    private HttpRequestMessage Request(HttpMethod method,string path,object? body,bool authenticate,bool playerControl=false)
    {
        var request = new HttpRequestMessage(method,Server + (playerControl ? "" : "/tester/v1") + path);
        if (authenticate)
        {
            if (Session is null) throw new TesterException("Authorize Steam in Settings first.");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer",Session.Token);
        }
        if (body is not null) request.Content = JsonContent.Create(body,options:Json);
        return request;
    }
    private async Task CheckAsync(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        if (response.StatusCode == HttpStatusCode.Unauthorized) { Forget(); throw new TesterException("Your server session expired. Authorize Steam again."); }
        throw new TesterException(response.StatusCode switch
        {
            HttpStatusCode.Forbidden => "Tester access or the code was refused. Check the code or contact the testing administrator.",
            HttpStatusCode.Conflict => "A newer game update is available. Check tester access and merge again.",
            HttpStatusCode.TooManyRequests => "Too many attempts. Please wait before trying again.",
            _ => "The tester service is unavailable. Please try again later.",
        });
    }
    private async Task<T> SendAsync<T>(HttpMethod method,string path,object? body,CancellationToken ct,bool authenticate=true,bool playerControl=false)
    {
        using var request = Request(method,path,body,authenticate,playerControl);
        using var response = await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
        await CheckAsync(response);
        var bytes = await ReadLimitedAsync(response,2*1024*1024,ct);
        try { return JsonSerializer.Deserialize<T>(bytes,Json) ?? throw new TesterException("The tester server returned an empty response."); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
    /// <summary>Downloads a signed package in parallel pieces with a stall timeout, retries and progress
    /// (<see cref="PackageDownloader"/>). <paramref name="resumeFile"/> keeps partial data on disk; never pass one for
    /// a secret package.</summary>
    public Task<byte[]> DownloadAsync(TesterRelease release,TesterPackage package,CancellationToken ct,IReporter? reporter=null,string? step=null,string? resumeFile=null)
    {
        var prefix=release.PublicExportVersion==1?"/character-export":"";
        HttpRequestMessage Piece(long? from,long? to)
        {
            var request=Request(HttpMethod.Get,$"{prefix}/packages/{release.ReleaseId}/{package.Sha256}",null,release.PublicExportVersion!=1);
            if(from is not null) request.Headers.Range=new RangeHeaderValue(from,to);
            return request;
        }
        return new PackageDownloader(http,Piece,CheckAsync,package.Bytes,package.Sha256,reporter,step??"Downloading",resumeFile).RunAsync(ct);
    }
    internal static async Task<byte[]> ReadLimitedAsync(HttpResponseMessage response,long limit,CancellationToken ct)
    {
        if (limit < 0 || limit > 512L*1024*1024 || response.Content.Headers.ContentLength > limit)
            throw new TesterException("The server response exceeded its permitted size.");
        await using var source = await response.Content.ReadAsStreamAsync(ct);
        using var target = new MemoryStream();
        var buffer = new byte[65536];
        try
        {
            int count;
            while ((count = await source.ReadAsync(buffer,ct)) != 0)
            {
                if (target.Length + count > limit) throw new TesterException("The server response exceeded its permitted size.");
                await target.WriteAsync(buffer.AsMemory(0,count),ct);
            }
            return target.ToArray();
        }
        finally { CryptographicOperations.ZeroMemory(buffer); if (target.TryGetBuffer(out var segment)) CryptographicOperations.ZeroMemory(segment.AsSpan()); }
    }
    public void Dispose() => http.Dispose();
}
