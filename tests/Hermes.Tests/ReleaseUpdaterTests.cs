using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hermes.Core;

internal static class ReleaseUpdaterTests
{
    private sealed class Handler(Func<Uri, HttpResponseMessage> response) : HttpMessageHandler
    {
        internal int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            if (request.Headers.Authorization != null) throw new IOException("No credentials should leave the app");
            return Task.FromResult(response(request.RequestUri!));
        }
    }

    internal static async Task Run(string root, Action<bool,string> check)
    {
        Directory.CreateDirectory(root);
        var version = new Version(0,8,84);
        var old = new Version(0,8,83);
        var name = ReleaseUpdater.AssetName(version);
        const string prefix = "https://github.com/jhham0322/HermesDevDesk/releases/download/v0.8.84/";
        const string cdn = "https://release-assets.githubusercontent.com/owned-fixture/";
        using var key = RSA.Create(3072);
        var payload = Encoding.UTF8.GetBytes("OWNED TEST BYTES NOT AN EXECUTABLE");
        var digest = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        byte[] Manifest(string asset = "", string sha = "", string ver = "0.8.84") => JsonSerializer.SerializeToUtf8Bytes(new {
            purpose = "HermesDevDesk stable installer v1", repository = "jhham0322/HermesDevDesk", version = ver,
            asset = asset.Length == 0 ? name : asset, sha256 = sha.Length == 0 ? digest : sha, bytes = payload.Length });
        byte[] Sign(byte[] m) => key.SignData(m,HashAlgorithmName.SHA256,RSASignaturePadding.Pss);
        byte[] manifest=Manifest(), signature=Sign(manifest);
        int fullDownloads=0;
        bool corrupt = false, unsafeRedirect = false, unsigned = false, prerelease = false;
        var releaseAsset = new[] {name, name+".manifest.json", name+".manifest.sig"};
        var handler = new Handler(uri =>
        {
            if (uri.IdnHost == "api.github.com")
                return new HttpResponseMessage(HttpStatusCode.OK) { Content=new StringContent(JsonSerializer.Serialize(new {
                    tag_name="v0.8.84", draft=false, prerelease, assets=(unsigned ? releaseAsset.Take(1) : releaseAsset).Select(file=>new {
                        name=file, state="uploaded", browser_download_url=prefix+file})})) };
            if (uri.IdnHost == "github.com")
            {
                var redirect=new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location=new Uri((unsafeRedirect?"https://untrusted.example/":cdn)+uri.Segments.Last());
                return redirect;
            }
            if (uri.IdnHost != "release-assets.githubusercontent.com") throw new IOException("unapproved destination used");
            if (uri.Segments.Last()==name) fullDownloads++;
            var data=uri.Segments.Last() switch {
                var x when x.EndsWith(".json") => manifest,
                var x when x.EndsWith(".sig") => signature,
                _ => corrupt ? Encoding.UTF8.GetBytes("BAD!! TEST BYTES NOT AN EXECUTABLE") : payload };
            return new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(data)};
        });
        async Task Reject(Func<Task> op,string label)
        { try { await op(); } catch (IOException) { check(true,label); return; } check(false,label); }
        using var client = new ReleaseUpdater(handler,key.ExportSubjectPublicKeyInfoPem());
        var offer = await client.CheckAsync(old,CancellationToken.None) ?? throw new IOException("fixture release missing");
        check(offer.Version==version && offer.SignedAssetsPublished,"Official stable asset and fixed companion names");
        check(await client.CheckAsync(version,CancellationToken.None)==null,"Current or older versions never downloaded");
        prerelease=true; check(await client.CheckAsync(old,CancellationToken.None)==null,"Prerelease rejected"); prerelease=false;
        var staged=await client.DownloadVerifiedAsync(offer,old,root,CancellationToken.None);
        check(File.ReadAllBytes(staged.Path).SequenceEqual(payload) && staged.Sha256==digest,"Pinned signature and byte digest verified before atomic stage");
        var again=await client.DownloadVerifiedAsync(offer,old,root,CancellationToken.None);
        check(fullDownloads==1 && again.Path!=staged.Path && File.ReadAllBytes(again.Path).SequenceEqual(payload),
            "Retry uses verified cached bytes with a fresh handshake file, not a second network transfer");
        File.WriteAllBytes(staged.Path, new byte[payload.Length]); File.Delete(again.Path);
        corrupt=true; await Reject(()=>client.DownloadVerifiedAsync(offer,old,root,CancellationToken.None),"Corrupt binary never staged"); corrupt=false;
        unsafeRedirect=true; await Reject(()=>client.DownloadVerifiedAsync(offer,old,root,CancellationToken.None),"Non-GitHub redirect rejected before sending requests"); unsafeRedirect=false;
        signature[0]^=1; await Reject(()=>client.DownloadVerifiedAsync(offer,old,root,CancellationToken.None),"Bad signature blocks installer download"); signature=Sign(manifest);
        manifest=Manifest(ver:"0.8.80"); signature=Sign(manifest);
        await Reject(()=>client.DownloadVerifiedAsync(offer,old,root,CancellationToken.None),"Valid signature for another version is not accepted");
        manifest=Manifest(asset:"other.exe"); signature=Sign(manifest);
        await Reject(()=>client.DownloadVerifiedAsync(offer,old,root,CancellationToken.None),"Signed arbitrary executable still rejected");
        using var unpinned=new ReleaseUpdater(new Handler(_=>throw new IOException("unexpected network")),null);
        check(!unpinned.HasPublisherPin,"No production pin means no trust");
        await Reject(()=>unpinned.DownloadVerifiedAsync(offer,old,root,CancellationToken.None),"Absent pin blocks even a nominally signed offer");
        unsigned=true;
        var unsignedOffer = await client.CheckAsync(old,CancellationToken.None) ?? throw new IOException("must surface manual release notification");
        check(!unsignedOffer.SignedAssetsPublished && ReleaseUpdater.ReleasePage(unsignedOffer.Version).AbsoluteUri.EndsWith("releases/tag/v0.8.84"),
            "Unsigned release can be announced without downloading or installing");
        check(Directory.GetFiles(root).Length==1,"No partial or unverified installer files remain");
        check(ReleaseUpdater.EligibleForAutomaticInstall(true,true,true,true,old,version,version) &&
            !ReleaseUpdater.EligibleForAutomaticInstall(true,true,false,true,old,version,version) &&
            !ReleaseUpdater.EligibleForAutomaticInstall(true,false,true,true,old,version,version) &&
            !ReleaseUpdater.EligibleForAutomaticInstall(false,true,true,true,old,version,version) &&
            !ReleaseUpdater.EligibleForAutomaticInstall(true,true,true,false,old,version,version) &&
            !ReleaseUpdater.EligibleForAutomaticInstall(true,true,true,true,version,version,version) &&
            !ReleaseUpdater.EligibleForAutomaticInstall(true,true,true,true,old,version,old),
            "Automatic apply requires pin, explicit consent, idle app, exact stable cache and standard per-user install");
    }
}
