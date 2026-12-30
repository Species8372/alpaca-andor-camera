using System.Reflection;
using System.Runtime.InteropServices;

namespace Zyla.AndorSdk3.Tests;

public class InteropTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void ConvertsHeaderBooleanConstants(int native, bool expected) =>
        Assert.Equal(expected, AndorSdk3Session.ToBoolean(native));

    [Fact]
    public void RejectsUndocumentedBoolean() =>
        Assert.Throws<InvalidDataException>(() => AndorSdk3Session.ToBoolean(-1));

    [Fact]
    public void ReservesSpaceForStringTerminator() =>
        Assert.Equal(65, AndorSdk3Session.StringCapacity(64));

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MaxValue)]
    public void RejectsInvalidStringLengths(int length) =>
        Assert.Throws<InvalidDataException>(() => AndorSdk3Session.StringCapacity(length));

    [Fact]
    public void SuccessIsNotAnError() => Sdk3Exception.Check(0, "AT_InitialiseLibrary");

    [Theory]
    [InlineData(7, "AT_ERR_INDEXNOTAVAILABLE")]
    [InlineData(8, "AT_ERR_INDEXNOTIMPLEMENTED")]
    [InlineData(12345, "Unknown SDK3 status")]
    public void PreservesNativeErrorContext(int status, string description)
    {
        var error = Assert.Throws<Sdk3Exception>(() =>
            Sdk3Exception.Check(status, "AT_GetEnumStringByIndex", "PixelEncoding", 3));
        Assert.Equal(status, error.Code);
        Assert.Equal("AT_GetEnumStringByIndex", error.Operation);
        Assert.Equal("PixelEncoding", error.Feature);
        Assert.Equal(3, error.Index);
        Assert.Contains(description, error.Message);
    }

    [Fact]
    public void NativeCallsUseExactWindowsExportsAndWideStrings()
    {
        var imports = typeof(NativeMethods).GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
            .Where(m => m.GetCustomAttribute<DllImportAttribute>() != null);
        Assert.NotEmpty(imports);
        foreach (var method in imports)
        {
            var import = method.GetCustomAttribute<DllImportAttribute>()!;
            Assert.True(import.ExactSpelling);
            Assert.Equal(CallingConvention.StdCall, import.CallingConvention);
            if (method.GetParameters().Any(p => p.ParameterType == typeof(string)))
                Assert.Equal(CharSet.Unicode, import.CharSet);
        }
    }

    [Fact]
    public void SetIntPassesSigned64BitValueByValue()
    {
        var setter = typeof(NativeMethods).GetMethod("AT_SetInt", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.Equal(typeof(int), setter.ReturnType);
        Assert.Equal(new[] { typeof(int), typeof(string), typeof(long) },
            setter.GetParameters().Select(p => p.ParameterType));
    }

    [Fact]
    public void SetFloatPassesDoubleByValue()
    {
        var setter = typeof(NativeMethods).GetMethod("AT_SetFloat", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.Equal(typeof(int), setter.ReturnType);
        Assert.Equal(new[] { typeof(int), typeof(string), typeof(double) },
            setter.GetParameters().Select(p => p.ParameterType));
        Assert.Equal(CharSet.Unicode, setter.GetCustomAttribute<DllImportAttribute>()!.CharSet);
    }

    [Fact]
    public void RegionWritesRespectAxisOrderAndOneBasedCoordinates()
    {
        var writes = new List<(string, long)>();
        AndorSdk3Session.WriteRegion(new(32, 64, 512, 256), (name, value) => writes.Add((name, value)));
        Assert.Equal(new[] { ("AOIWidth", 512L), ("AOILeft", 33L), ("AOIHeight", 256L), ("AOITop", 65L) },
            writes);
    }

    [Fact]
    public void BufferSignaturesMatchAtCore()
    {
        var flags = BindingFlags.NonPublic | BindingFlags.Static;
        var wait = typeof(NativeMethods).GetMethod("AT_WaitBuffer", flags)!.GetParameters();
        Assert.Equal(new[] { typeof(int), typeof(nint).MakeByRefType(), typeof(int).MakeByRefType(), typeof(uint) },
            wait.Select(p => p.ParameterType));
        Assert.True(wait[1].IsOut && wait[2].IsOut);
        var queue = typeof(NativeMethods).GetMethod("AT_QueueBuffer", flags)!.GetParameters();
        Assert.Equal(new[] { typeof(int), typeof(nint), typeof(int) }, queue.Select(p => p.ParameterType));
    }
}
