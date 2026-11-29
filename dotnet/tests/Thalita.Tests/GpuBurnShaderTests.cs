using Vortice.D3DCompiler;
using Xunit;

namespace Thalita.Tests;

public sealed class GpuBurnShaderTests
{
    [Theory]
    [InlineData("VSMain", "vs_4_0")]
    [InlineData("PSNormal", "ps_4_0")]
    [InlineData("PSHigh", "ps_4_0")]
    [InlineData("PSExtreme", "ps_4_0")]
    [InlineData("VSFullscreen", "vs_4_0")]
    [InlineData("PSPresent", "ps_4_0")]
    public void GpuStressShadersCompileWithoutCreatingAGpuDevice(string entryPoint, string profile)
    {
        string shaderPath = Path.Combine(AppContext.BaseDirectory, "Assets", "GpuBurn.hlsl");

        ReadOnlyMemory<byte> bytecode = Compiler.CompileFromFile(shaderPath, entryPoint, profile);

        Assert.True(File.Exists(shaderPath));
        Assert.NotEmpty(bytecode.ToArray());
    }
}
