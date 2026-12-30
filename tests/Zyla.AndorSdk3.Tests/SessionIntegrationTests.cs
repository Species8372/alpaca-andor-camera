namespace Zyla.AndorSdk3.Tests;

public class SessionIntegrationTests
{
    private sealed class CameraFactAttribute : FactAttribute
    {
        public CameraFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ZYLA_TEST_SDK")) ||
                string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ZYLA_TEST_SERIAL")))
                Skip = "Set ZYLA_TEST_SDK and ZYLA_TEST_SERIAL to opt in to read-only hardware tests.";
        }
    }

    [CameraFact]
    [Trait("Category", "Hardware")]
    public void RejectsWrongCameraAndReopensAfterDisposal()
    {
        string sdk = Environment.GetEnvironmentVariable("ZYLA_TEST_SDK")!;
        string serial = Environment.GetEnvironmentVariable("ZYLA_TEST_SERIAL")!;

        var mismatch = Assert.Throws<InvalidOperationException>(() =>
        {
            using var unexpected = AndorSdk3Session.Open(sdk, serial + "-wrong");
        });
        Assert.Contains(serial + "-wrong", mismatch.Message);

        using (var any = AndorSdk3Session.Open(sdk, ""))
            Assert.Equal(serial, any.ReadString("SerialNumber"));

        var first = AndorSdk3Session.Open(sdk, serial);
        using (first)
        {
            Assert.Equal(serial, first.ReadString("SerialNumber"));
            Assert.Throws<InvalidOperationException>(() => AndorSdk3Session.Open(sdk, serial));
            Assert.True(first.ReadInteger("SensorWidth") > 0);
            Assert.True(first.ReadInteger("SensorHeight") > 0);
            Assert.Throws<ArgumentException>(() => first.ReadInteger("AOIWidth\0suffix"));
        }

        using var second = AndorSdk3Session.Open(sdk, serial);
        first.Dispose(); // A stale instance must not finalise the new session.
        Assert.Throws<ObjectDisposedException>(() => first.ReadString("SerialNumber"));
        Assert.Equal(serial, second.ReadString("SerialNumber"));
        int encoding = second.ReadEnumIndex("PixelEncoding");
        Assert.True(second.IsEnumIndexImplemented("PixelEncoding", encoding));
        Assert.NotEmpty(second.ReadEnumLabel("PixelEncoding", encoding));
    }
}
