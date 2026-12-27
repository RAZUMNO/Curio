using System.Security.Cryptography;
using Curio.Online.Updates;

// keygen <private.pem>              makes a key and prints the public half for ReleaseKeys.cs
// sign <list> [--key <private.pem>] writes <list>.sig; without --key the key is in CURIO_UPDATE_KEY
//
// No message repeats an argument or an exception: either could be the key itself.
return args switch
{
    ["keygen", var pem] => Keygen(pem),
    ["sign", var list] => Sign(list, null),
    ["sign", var list, "--key", var pem] => Sign(list, pem),
    _ => Fail(2, "usage: keygen <private.pem> | sign <list> [--key <private.pem>]"),
};

static int Keygen(string path)
{
    using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    try
    {
        // CreateNew: a key that is there is never written over.
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var writer = new StreamWriter(path, options);
        writer.WriteLine(key.ExportPkcs8PrivateKeyPem());
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
    {
        return Fail(1, "the key was not written: the file exists already or cannot be made");
    }

    Console.WriteLine(Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
    return 0;
}

static int Sign(string list, string? keyFile)
{
    try
    {
        var pem = keyFile is null ? Environment.GetEnvironmentVariable("CURIO_UPDATE_KEY") : File.ReadAllText(keyFile);
        if (string.IsNullOrWhiteSpace(pem)) return Fail(1, "no key: give --key or set CURIO_UPDATE_KEY");

        using var key = ECDsa.Create();
        key.ImportFromPem(pem);
        var bytes = File.ReadAllBytes(list);
        var signature = Convert.ToBase64String(
            key.SignData(bytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

        // The app's own check, so that a key of another kind is noticed here and not by every installed Curio.
        if (!ReleaseSignature.IsValid(bytes, signature, [Convert.ToBase64String(key.ExportSubjectPublicKeyInfo())]))
        {
            return Fail(1, "not signed: the key is not a P-256 key");
        }

        File.WriteAllText(list + ".sig", signature);
        Console.WriteLine("signed");
        return 0;
    }
    // PlatformNotSupportedException: what Windows says of a point that is not on the curve.
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or CryptographicException
        or PlatformNotSupportedException)
    {
        return Fail(1, "not signed: the list or the key could not be read, or it is no private key");
    }
}

static int Fail(int code, string reason)
{
    Console.Error.WriteLine(reason);
    return code;
}
