using System.Buffers.Binary;
using Thalita.Core;
using Thalita.WindowsIntegration;
using Xunit;

namespace Thalita.Tests;

public sealed class NvmeHealthLogReaderTests
{
    [Fact]
    public void QueryBufferRequestsOnlyTheStandardNvmeHealthLog()
    {
        byte[] query = NvmeHealthLogReader.BuildQueryBuffer();

        Assert.Equal(560, query.Length);
        Assert.Equal(50u, Read(query, 0)); // StorageDeviceProtocolSpecificProperty
        Assert.Equal(0u, Read(query, 4)); // PropertyStandardQuery
        Assert.Equal(3u, Read(query, 8)); // ProtocolTypeNvme
        Assert.Equal(2u, Read(query, 12)); // NVMeDataTypeLogPage
        Assert.Equal(2u, Read(query, 16)); // NVME_LOG_PAGE_HEALTH_INFO
        Assert.Equal(40u, Read(query, 24));
        Assert.Equal(512u, Read(query, 28));
    }

    [Fact]
    public void ResponseParserExtractsOnlyACompleteNvmeHealthPage()
    {
        byte[] response = CreateResponse();
        response[48] = 0x08;
        response[49] = 0x41;

        Assert.True(NvmeHealthLogReader.TryExtractHealthLog(response, response.Length, out byte[] log));
        Assert.Equal(512, log.Length);
        Assert.Equal(0x08, log[0]);
        Assert.Equal(0x41, log[1]);
    }

    [Fact]
    public void ResponseParserRejectsWrongProtocolTruncatedPageAndInvalidDescriptor()
    {
        byte[] wrongProtocol = CreateResponse();
        BinaryPrimitives.WriteUInt32LittleEndian(wrongProtocol.AsSpan(8, 4), 1);
        Assert.False(NvmeHealthLogReader.TryExtractHealthLog(wrongProtocol, wrongProtocol.Length, out _));

        byte[] shortPage = CreateResponse();
        Assert.False(NvmeHealthLogReader.TryExtractHealthLog(shortPage, 559, out _));

        byte[] invalidOffset = CreateResponse();
        BinaryPrimitives.WriteUInt32LittleEndian(invalidOffset.AsSpan(24, 4), uint.MaxValue);
        Assert.False(NvmeHealthLogReader.TryExtractHealthLog(invalidOffset, invalidOffset.Length, out _));

        Assert.False(NvmeHealthLogReader.TryExtractHealthLog(new byte[47], 47, out _));
    }

    private static byte[] CreateResponse()
    {
        byte[] response = new byte[560];
        BinaryPrimitives.WriteUInt32LittleEndian(response.AsSpan(0, 4), 48);
        BinaryPrimitives.WriteUInt32LittleEndian(response.AsSpan(4, 4), 48);
        BinaryPrimitives.WriteUInt32LittleEndian(response.AsSpan(8, 4), 3);
        BinaryPrimitives.WriteUInt32LittleEndian(response.AsSpan(12, 4), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(response.AsSpan(24, 4), 40);
        BinaryPrimitives.WriteUInt32LittleEndian(response.AsSpan(28, 4), 512);
        return response;
    }

    private static uint Read(byte[] buffer, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(offset, 4));
}
