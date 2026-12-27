using System.Security.Cryptography;

namespace Curio.Online.Tests;

/// <summary>A key pair made when the test runs: no key is ever in the repository.</summary>
internal sealed class TestKey : IDisposable
{
    private readonly ECDsa _key;

    public TestKey(ECCurve? curve = null) => _key = ECDsa.Create(curve ?? ECCurve.NamedCurves.nistP256);

    public string Public => Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo());

    public byte[] SignatureBytes(byte[] data, DSASignatureFormat format = DSASignatureFormat.IeeeP1363FixedFieldConcatenation) =>
        _key.SignData(data, HashAlgorithmName.SHA256, format);

    public string Sign(byte[] data) => Convert.ToBase64String(SignatureBytes(data));

    public void Dispose() => _key.Dispose();
}
