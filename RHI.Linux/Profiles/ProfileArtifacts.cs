using System.Net;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using RHI.Linux.Transactions;
using RenoDXCommander.Services;

namespace RHI.Linux.Profiles;

internal sealed class VerifiedProfileArtifacts(DirectoryInfo temporary, byte[] reShade, string addonPath) : IDisposable
{
    internal Stream OpenReShade() => new MemoryStream(reShade, writable: false);
    internal Stream OpenRenoDx() => File.OpenRead(addonPath);
    public void Dispose() => temporary.Delete(recursive: true);
}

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
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        var temp = Directory.CreateTempSubdirectory("rhi-profile-artifacts-");
        try
        {
            // The add-on can be much larger than the installer or extracted proxy.
            string addonPath = Path.Combine(temp.FullName, "addon.bin");
            await using (var output = new FileStream(addonPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                bufferSize: 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await DownloadAsync(profile.Addon, output, deadline.Token);
                ValidateDll(profile.RenoDx, output);
            }
            if (profile.Installer.Size > 16 * 1024 * 1024)
                throw new InvalidDataException("The selected ReShade installer exceeds the extraction budget.");
            using var installer = new MemoryStream(profile.Installer.Size);
            await DownloadAsync(profile.Installer, installer, deadline.Token);
            var reshade = await SevenZipMember.ExtractAsync(installer.ToArray(), profile.ReShade, deadline.Token);
            ValidateDll(profile.ReShade, reshade);
            return new(temp, reshade, addonPath);
        }
        catch
        {
            temp.Delete(recursive: true);
            throw;
        }
    }

    private async Task DownloadAsync(ArtifactPin pin, Stream output, CancellationToken cancellation)
    {
        if (pin.Url.Scheme != Uri.UriSchemeHttps || pin.Size is <= 0 or > FileTransactionStore.MaxFileBytes)
            throw new InvalidDataException("A profile artifact must use HTTPS and fit the size budget.");
        using var request = new HttpRequestMessage(HttpMethod.Get, pin.Url);
        request.Headers.UserAgent.ParseAdd("RHI-Linux/0.1");
        if (pin.Url.Host == "reshade.me")
            request.Headers.Referrer = new("https://reshade.me/");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation);
        if (response.StatusCode != HttpStatusCode.OK || response.RequestMessage?.RequestUri != pin.Url
            || response.Content.Headers.ContentLength is { } length && length != pin.Size)
            throw new InvalidDataException($"Unexpected response for pinned artifact '{pin.Url}'.");

        await using var stream = await response.Content.ReadAsStreamAsync(cancellation);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            int remaining = pin.Size;
            while (remaining > 0)
            {
                int count = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(remaining, buffer.Length)), cancellation);
                if (count == 0)
                    throw new InvalidDataException($"Truncated artifact '{pin.Url}'.");
                hash.AppendData(buffer.AsSpan(0, count));
                await output.WriteAsync(buffer.AsMemory(0, count), cancellation);
                remaining -= count;
            }
            if (await stream.ReadAsync(buffer.AsMemory(0, 1), cancellation) != 0
                || Convert.ToHexStringLower(hash.GetHashAndReset()) != pin.Sha256)
                throw new InvalidDataException($"Size or SHA-256 mismatch for '{pin.Url}'.");
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
    }

    internal static void ValidateDll(DllPin pin, byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        ValidateDll(pin, stream);
    }

    internal static void ValidateDll(DllPin pin, Stream stream)
    {
        stream.Position = 0;
        if (stream.Length != pin.Size || Convert.ToHexStringLower(SHA256.HashData(stream)) != pin.Sha256)
            throw new InvalidDataException($"Size or SHA-256 mismatch for '{pin.FileName}'.");
        stream.Position = 0;
        var machine = PeHeaderReader.ReadMachine(stream);
        stream.Position = 0;
        using var pe = new PEReader(stream, PEStreamOptions.LeaveOpen);
        if (machine != pin.Machine || !pe.PEHeaders.IsDll || pe.PEHeaders.PEHeader is null)
            throw new InvalidDataException($"Wrong PE format or architecture for '{pin.FileName}'.");
    }
}
