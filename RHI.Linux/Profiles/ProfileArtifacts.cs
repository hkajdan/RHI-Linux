using System.Net;
using System.Reflection.PortableExecutable;
using RHI.Linux.Transactions;
using RenoDXCommander.Services;

namespace RHI.Linux.Profiles;

internal sealed record VerifiedProfileArtifacts(byte[] ReShade, byte[] RenoDx);

internal sealed class ProfileArtifacts(HttpClient http)
{
    internal static HttpClient CreateClient() => new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.None,
        UseCookies = false
    }) { Timeout = TimeSpan.FromSeconds(60) };

    public async Task<VerifiedProfileArtifacts> FetchAsync(RenoDxProfile profile, CancellationToken cancellation = default)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(90));
        var addon = await DownloadAsync(profile.Addon, deadline.Token);
        ValidateDll(profile.RenoDx, addon);
        var installer = await DownloadAsync(profile.Installer, deadline.Token);
        var reshade = await SevenZipMember.ExtractAsync(installer, profile.ReShade, deadline.Token);
        ValidateDll(profile.ReShade, reshade);
        return new(reshade, addon);
    }

    internal async Task<byte[]> DownloadAsync(ArtifactPin pin, CancellationToken cancellation)
    {
        if (pin.Url.Scheme != Uri.UriSchemeHttps)
            throw new InvalidDataException("A profile artifact must use HTTPS.");
        using var request = new HttpRequestMessage(HttpMethod.Get, pin.Url);
        request.Headers.UserAgent.ParseAdd("RHI-Linux/0.1");
        if (pin.Url.Host == "reshade.me")
            request.Headers.Referrer = new("https://reshade.me/");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation);
        if (response.StatusCode != HttpStatusCode.OK || response.RequestMessage?.RequestUri != pin.Url
            || response.Content.Headers.ContentLength is { } length && length != pin.Size)
            throw new InvalidDataException($"Unexpected response for pinned artifact '{pin.Url}'.");
        await using var stream = await response.Content.ReadAsStreamAsync(cancellation);
        var bytes = new byte[pin.Size];
        await stream.ReadExactlyAsync(bytes, cancellation);
        var extra = new byte[1];
        if (await stream.ReadAsync(extra, cancellation) != 0 || FileImage.Hash(bytes) != pin.Sha256)
            throw new InvalidDataException($"Size or SHA-256 mismatch for '{pin.Url}'.");
        return bytes;
    }

    internal static void ValidateDll(DllPin pin, byte[] bytes)
    {
        if (bytes.Length != pin.Size || FileImage.Hash(bytes) != pin.Sha256)
            throw new InvalidDataException($"Size or SHA-256 mismatch for '{pin.FileName}'.");
        using var stream = new MemoryStream(bytes, writable: false);
        var machine = PeHeaderReader.ReadMachine(stream);
        stream.Position = 0;
        using var pe = new PEReader(stream, PEStreamOptions.LeaveOpen);
        if (machine != pin.Machine || !pe.PEHeaders.IsDll || pe.PEHeaders.PEHeader is null)
            throw new InvalidDataException($"Wrong PE format or architecture for '{pin.FileName}'.");
    }
}
