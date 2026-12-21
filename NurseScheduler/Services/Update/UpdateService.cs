using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace NurseScheduler.Services.Update;

/// <summary>GitHub Releases에서 찾은 새 버전과 이 플랫폼용 배포 파일.</summary>
public sealed record UpdateInfo(
    AppVersion Version,
    string ReleaseUrl,
    string ReleaseNotes,
    string AssetName,
    Uri DownloadUrl,
    long Size,
    string Sha256);

/// <summary>
/// GitHub Releases의 최신 릴리즈를 확인하고, 현재 플랫폼(RID)용 배포 파일을 내려받아 SHA-256으로 검증한다.
/// 설치(파일 교체)는 <see cref="UpdateInstaller"/>가 맡는다.
/// </summary>
public sealed class UpdateService
{
    public const string Repository = "bytecakelake/Nurse-Scheduler";

    /// <summary>릴리즈 페이지와 배포 파일은 이 저장소의 GitHub 주소에서만 받아들인다.</summary>
    private const string RepositoryUrl = $"https://github.com/{Repository}/";
    private const string DownloadPathPrefix = $"/{Repository}/releases/download/";

    private readonly HttpClient _http;
    private readonly Uri _latestReleaseUrl;

    public UpdateService(HttpClient? http = null, Uri? latestReleaseUrl = null)
    {
        _http = http ?? CreateDefaultClient();
        _latestReleaseUrl = latestReleaseUrl ?? new Uri($"https://api.github.com/repos/{Repository}/releases/latest");
    }

    /// <summary>
    /// 자동 업데이트를 할 수 있는 실행 형태인지. <c>dotnet publish</c>로 만든 배포용 빌드에서만 true다
    /// (NurseScheduler.csproj가 게시할 때만 AUTO_UPDATE를 정의한다). <c>dotnet run</c>이나 테스트에서는
    /// 빌드 출력 폴더를 덮어쓰지 않도록 건너뛴다. PublishAot 때문에 JIT 실행에서도
    /// RuntimeFeature.IsDynamicCodeSupported가 false라 그 값으로는 구분할 수 없다.
    /// </summary>
#if AUTO_UPDATE
    public static bool IsSupportedBuild => true;
#else
    public static bool IsSupportedBuild => false;
#endif

    /// <summary>이 저장소의 GitHub 주소인지. 문자열 앞부분이 아니라 해석한 경로로 비교해 <c>..</c> 우회를 막는다.</summary>
    internal static bool IsRepositoryUrl(string? url, string pathPrefix) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.IsDefaultPort
        && string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase)
        && uri.AbsolutePath.StartsWith(pathPrefix, StringComparison.Ordinal);

    /// <summary>실행 중인 앱의 버전. 어셈블리 정보 버전(&lt;Version&gt;)에서 읽는다.</summary>
    public static AppVersion CurrentVersion
    {
        get
        {
            var info = typeof(UpdateService).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            return AppVersion.TryParse(info, out var v) ? v : new AppVersion(0, 0, 0, null);
        }
    }

    /// <summary>현재 실행 환경의 RID(win-x64, osx-arm64 등).</summary>
    public static string CurrentRid => RuntimeInformation.RuntimeIdentifier;

    /// <summary>릴리즈 워크플로가 만드는 배포 파일 이름(installer/*, release.yml과 맞춰야 한다).</summary>
    public static string? AssetNameFor(AppVersion version, string rid) => rid switch
    {
        _ when rid.StartsWith("win-", StringComparison.Ordinal) => $"NurseScheduler-{version}-{rid}-setup.exe",
        _ when rid.StartsWith("osx-", StringComparison.Ordinal) => $"NurseScheduler-{version}-{rid}.zip",
        _ when rid.StartsWith("linux-", StringComparison.Ordinal) => $"NurseScheduler-{version}-{rid}.tar.gz",
        _ => null,
    };

    /// <summary>
    /// 최신 릴리즈가 현재 버전보다 높고 이 플랫폼용 배포 파일이 있으면 그 정보를, 아니면 null을 돌려준다.
    /// </summary>
    public async Task<UpdateInfo?> CheckAsync(AppVersion current, string rid, CancellationToken cancellationToken = default)
    {
        using var response = await _http.GetAsync(_latestReleaseUrl, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var release = await JsonSerializer.DeserializeAsync(stream, UpdateJsonContext.Default.GitHubRelease, cancellationToken)
            .ConfigureAwait(false);

        return SelectUpdate(release, current, rid);
    }

    internal static UpdateInfo? SelectUpdate(GitHubRelease? release, AppVersion current, string rid)
    {
        if (release is null || release.Draft || release.Prerelease ||
            !AppVersion.TryParse(release.TagName, out var latest) || !(latest > current))
        {
            return null;
        }

        string? assetName = AssetNameFor(latest, rid);
        var asset = release.Assets?.FirstOrDefault(a => a.Name == assetName);
        if (asset?.Name is null || asset.BrowserDownloadUrl is null ||
            asset.Digest is not { } digest || !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
        {
            // 검증할 해시가 없는 파일은 설치하지 않는다.
            return null;
        }

        if (!IsRepositoryUrl(asset.BrowserDownloadUrl, DownloadPathPrefix))
        {
            // 이 저장소의 릴리즈 다운로드 주소가 아니면 받지 않는다.
            return null;
        }

        return new UpdateInfo(
            latest,
            IsRepositoryUrl(release.HtmlUrl, $"/{Repository}/") ? release.HtmlUrl! : $"{RepositoryUrl}releases",
            release.Body ?? string.Empty,
            asset.Name,
            new Uri(asset.BrowserDownloadUrl),
            asset.Size,
            digest["sha256:".Length..].ToLowerInvariant());
    }

    /// <summary>
    /// 배포 파일을 <paramref name="directory"/>에 내려받고 SHA-256을 검증한다. 해시가 다르면 파일을 지우고 예외를 던진다.
    /// </summary>
    public async Task<string> DownloadAsync(
        UpdateInfo update,
        string directory,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, update.AssetName);
        string partial = path + ".part";

        using (var response = await _http.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                   .ConfigureAwait(false))
        {
            response.EnsureSuccessStatusCode();
            long total = response.Content.Headers.ContentLength ?? update.Size;
            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using var target = File.Create(partial);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

            var buffer = new byte[81920];
            long read = 0;
            int n;
            while ((n = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, n), cancellationToken).ConfigureAwait(false);
                hash.AppendData(buffer, 0, n);
                read += n;
                if (total > 0)
                {
                    progress?.Report((double)read / total);
                }
            }

            string actual = Convert.ToHexStringLower(hash.GetHashAndReset());
            if (!string.Equals(actual, update.Sha256, StringComparison.Ordinal))
            {
                target.Close();
                File.Delete(partial);
                throw new InvalidDataException("내려받은 파일이 릴리즈의 해시와 다릅니다. 업데이트를 중단했습니다.");
            }
        }

        File.Move(partial, path, overwrite: true);
        return path;
    }

    private static HttpClient CreateDefaultClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("NurseScheduler", CurrentVersion.ToString()));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }
}

internal sealed class GitHubRelease
{
    [JsonPropertyName("tag_name")] public string? TagName { get; set; }
    [JsonPropertyName("html_url")] public string? HtmlUrl { get; set; }
    [JsonPropertyName("body")] public string? Body { get; set; }
    [JsonPropertyName("draft")] public bool Draft { get; set; }
    [JsonPropertyName("prerelease")] public bool Prerelease { get; set; }
    [JsonPropertyName("assets")] public List<GitHubAsset>? Assets { get; set; }
}

internal sealed class GitHubAsset
{
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("size")] public long Size { get; set; }
    [JsonPropertyName("digest")] public string? Digest { get; set; }
    [JsonPropertyName("browser_download_url")] public string? BrowserDownloadUrl { get; set; }
}

/// <summary>NativeAOT용 System.Text.Json 소스 생성 컨텍스트.</summary>
[JsonSerializable(typeof(GitHubRelease))]
internal sealed partial class UpdateJsonContext : JsonSerializerContext;
