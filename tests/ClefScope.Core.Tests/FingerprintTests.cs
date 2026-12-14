using ClefScope.Core;

namespace ClefScope.Core.Tests;

public class FingerprintTests
{
    private static LogEvent Error(string message, string? exception, string? template = null) =>
        new(1, LogFormat.Clef, DateTimeOffset.UnixEpoch, EventLevel.Error, "Src", template, message, exception,
            null, null, new Dictionary<string, string>());

    [Fact]
    public void Same_error_with_different_values_gets_same_id()
    {
        var a = ErrorFingerprint.From(Error("Order 123 failed for 3f2a9c1e-5b7d-4e8a-9c21-7d4e5f6a8b90", null));
        var b = ErrorFingerprint.From(Error("Order 98765 failed for 11111111-2222-3333-4444-555555555555", null));

        Assert.Equal(a.Id, b.Id);
        Assert.Equal("Order #num failed for #guid", a.NormalizedMessage);
    }

    [Fact]
    public void Template_is_preferred_over_rendered_message()
    {
        var a = ErrorFingerprint.From(Error("Unhandled exception for /api/loans/1/renew", null, "Unhandled exception for {RequestPath}"));
        var b = ErrorFingerprint.From(Error("Unhandled exception for /api/books/9", null, "Unhandled exception for {RequestPath}"));

        Assert.Equal(a.Id, b.Id);
    }

    [Fact]
    public void Different_exception_types_with_same_template_are_separate_groups()
    {
        const string template = "Unhandled exception for {RequestPath}";
        var nullRef = ErrorFingerprint.From(Error("x", "System.NullReferenceException: Object reference not set\n   at A.B() in /a.cs:line 1", template));
        var timeout = ErrorFingerprint.From(Error("x", "System.InvalidOperationException: Timeout expired\n   at C.D() in /c.cs:line 2", template));

        Assert.NotEqual(nullRef.Id, timeout.Id);
        Assert.Equal("System.NullReferenceException", nullRef.ExceptionType);
        Assert.Equal("A.B()", nullRef.TopFrame);
    }

    [Fact]
    public void Exception_parts_are_extracted()
    {
        var (type, message, frame) = ErrorFingerprint.ParseException(
            "System.Threading.Tasks.TaskCanceledException: The request was canceled\n ---> System.TimeoutException: x\n   at X.Y.Z(Int32 id) in /src/x.cs:line 34\n   at Next.Frame()");

        Assert.Equal("System.Threading.Tasks.TaskCanceledException", type);
        Assert.Equal("The request was canceled", message);
        Assert.Equal("X.Y.Z(Int32 id)", frame);
    }

    [Fact]
    public void Top_frame_skips_framework_frames()
    {
        var (_, _, frame) = ErrorFingerprint.ParseException(
            "System.Threading.Tasks.TaskCanceledException: x\n   at System.Net.Http.HttpClient.HandleFailure(Exception e)\n   at App.Client.Get(Int32 id) in /a.cs:line 3");

        Assert.Equal("App.Client.Get(Int32 id)", frame);
    }

    [Fact]
    public void Exception_without_type_prefix_is_kept_as_message()
    {
        var (type, message, frame) = ErrorFingerprint.ParseException("something odd happened");

        Assert.Null(type);
        Assert.Equal("something odd happened", message);
        Assert.Null(frame);
    }

    [Theory]
    [InlineData("took 1234.5 ms", "took #num ms")]
    [InlineData("at 2026-11-03T02:10:00.123Z", "at #time")]
    [InlineData("key 'book:42' missing", "key #str missing")]
    [InlineData("addr 0x7ffde0", "addr #hex")]
    [InlineData("path /api/loans/42/renew", "path /api/loans/#num/renew")]
    [InlineData("version v1.8.3", "version v1.8.3")]
    [InlineData("sent 42.", "sent #num.")]
    public void Normalizer_replaces_variable_parts(string input, string expected)
    {
        Assert.Equal(expected, Normalizer.Normalize(input));
    }
}
