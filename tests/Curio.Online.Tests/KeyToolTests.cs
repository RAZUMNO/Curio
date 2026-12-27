using System.Diagnostics;
using System.Security.Cryptography;
using Curio.Online.Updates;

namespace Curio.Online.Tests;

/// <summary>Runs the built <c>Curio.Release</c> program, as the person who makes a release does.</summary>
public sealed class KeyToolTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("curio-keys-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string In(string name) => Path.Combine(_dir, name);

    private static async Task<(int Code, string Out, string Error)> Tool(string? secret, params string[] args)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet",
            [Path.Combine(AppContext.BaseDirectory, "Curio.Release.dll"), .. args])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment.Remove("CURIO_UPDATE_KEY");
        if (secret is not null) start.Environment["CURIO_UPDATE_KEY"] = secret;

        using var process = Process.Start(start)!;
        var ct = TestContext.Current.CancellationToken;
        var output = process.StandardOutput.ReadToEndAsync(ct);
        var error = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        return (process.ExitCode, (await output).Trim(), (await error).Trim());
    }

    [Fact]
    public async Task Keygen_never_overwrites_a_key_and_sign_verifies()
    {
        var made = await Tool(null, "keygen", In("private.pem"));
        Assert.Equal((0, ""), (made.Code, made.Error));
        var pem = File.ReadAllText(In("private.pem"));
        Assert.StartsWith("-----BEGIN PRIVATE KEY-----", pem);
        Assert.DoesNotContain("PRIVATE", made.Out);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(In("private.pem")));
        }

        var again = await Tool(null, "keygen", In("private.pem"));
        Assert.NotEqual(0, again.Code);
        Assert.Empty(again.Out);
        Assert.Equal(pem, File.ReadAllText(In("private.pem")));

        var list = """{"Assets":[]}"""u8.ToArray();
        File.WriteAllBytes(In("releases.win.json"), list);
        string[] keys = [made.Out];

        foreach (var (secret, args) in new (string?, string[])[]
                 {
                     (null, ["--key", In("private.pem")]),
                     (pem, []),
                 })
        {
            File.Delete(In("releases.win.json.sig"));
            var signed = await Tool(secret, ["sign", In("releases.win.json"), .. args]);
            Assert.Equal((0, ""), (signed.Code, signed.Error));
            Assert.DoesNotContain("PRIVATE", signed.Out);
            Assert.True(ReleaseSignature.IsValid(list, File.ReadAllText(In("releases.win.json.sig")), keys));
        }
    }

    [Theory]
    [InlineData("nothing")]
    [InlineData("garbage")]
    [InlineData("public")]
    [InlineData("P-384")]
    public async Task Sign_refuses_what_is_no_key_of_ours_and_tells_nothing_of_it(string kind)
    {
        using var other = ECDsa.Create(kind == "P-384" ? ECCurve.NamedCurves.nistP384 : ECCurve.NamedCurves.nistP256);
        var secret = kind switch
        {
            "nothing" => null,
            "garbage" => "s3cretS3cretS3cret",
            "public" => other.ExportSubjectPublicKeyInfoPem(),
            _ => other.ExportPkcs8PrivateKeyPem(),
        };
        File.WriteAllText(In("list"), "{}");

        // Once from the variable, once from a file, once pasted where the file's name belongs.
        var runs = new List<(int Code, string Out, string Error)> { await Tool(secret, "sign", In("list")) };
        if (secret is not null)
        {
            File.WriteAllText(In("key.pem"), secret);
            runs.Add(await Tool(null, "sign", In("list"), "--key", In("key.pem")));
            runs.Add(await Tool(null, "sign", In("list"), "--key", secret));
        }

        foreach (var run in runs)
        {
            Assert.Equal((1, ""), (run.Code, run.Out));
            Assert.NotEmpty(run.Error);
            Assert.DoesNotContain('\n', run.Error);
            foreach (var line in secret?.Split('\n', StringSplitOptions.RemoveEmptyEntries) ?? [])
            {
                Assert.DoesNotContain(line, run.Error);
            }
        }

        Assert.False(File.Exists(In("list.sig")));
    }

    [Theory]
    [InlineData]
    [InlineData("keygen")]
    [InlineData("sign")]
    [InlineData("sign", "list", "--key")]
    [InlineData("verify", "list")]
    public async Task A_wrong_call_exits_2(params string[] args)
    {
        var run = await Tool(null, args);

        Assert.Equal((2, ""), (run.Code, run.Out));
        Assert.StartsWith("usage:", run.Error);
    }
}
