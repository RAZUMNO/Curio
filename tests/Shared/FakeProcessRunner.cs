using TagSystem.Media.Video;

namespace TagSystem.TestSupport;

/// <summary>Records every run and answers each with the next queued result (fails the test when none is left).</summary>
public sealed class FakeProcessRunner : IProcessRunner
{
    private readonly Queue<ProcessResult> _results = new();
    private readonly List<Call> _calls = [];

    public sealed record Call(string Exe, IReadOnlyList<string> Args, TimeSpan Timeout, long MaxStdoutBytes);

    public IReadOnlyList<Call> Calls
    {
        get
        {
            lock (_calls)
                return [.. _calls];
        }
    }

    public FakeProcessRunner Returns(ProcessResult result)
    {
        lock (_calls)
            _results.Enqueue(result);
        return this;
    }

    public FakeProcessRunner ReturnsStdout(byte[] stdout) => Returns(new ProcessResult(0, stdout, "", TimedOut: false));

    public Task<ProcessResult> RunAsync(string exe, IReadOnlyList<string> args, TimeSpan timeout, long maxStdoutBytes, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_calls)
        {
            _calls.Add(new Call(exe, [.. args], timeout, maxStdoutBytes));
            if (_results.Count == 0)
                Assert.Fail($"unexpected run of {exe} {string.Join(' ', args)}");
            return Task.FromResult(_results.Dequeue());
        }
    }
}
