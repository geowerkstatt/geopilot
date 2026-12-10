using Geopilot.Pipeline.Ilitools;
using Geopilot.PipelineCore.Pipeline;
using Geowerkstatt.IlitoolsWrapperApi.Common;
using Geowerkstatt.IlitoolsWrapperApi.Ili2gpkg;
using Geowerkstatt.IlitoolsWrapperApi.Ilivalidator;
using Geowerkstatt.IlitoolsWrapperApi.XtfDiff;
using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Geopilot.Pipeline.Test.Ilitools;

/// <summary>
/// How the ilitools clients take a response that says nothing about the data: it throws, so the step fails.
/// </summary>
[TestClass]
public class IlitoolsClientResponseTest
{
    private static readonly RpcException Aborted = new(new Status(StatusCode.Aborted, "The ilivalidator process timed out."));

    private GrpcChannel channel;
    private DirectoryInfo directory;

    public TestContext TestContext { get; set; }

    [TestInitialize]
    public void SetUp()
    {
        // Never connected: the tests replay the response themselves.
        channel = GrpcChannel.ForAddress("http://localhost:1");
        directory = Directory.CreateTempSubdirectory("IlitoolsClientResponse_");
    }

    [TestCleanup]
    public void TearDown()
    {
        channel.Dispose();
        directory.Delete(recursive: true);
    }

    [TestMethod]
    public async Task IlivalidatorResponseWithoutStatusThrows()
    {
        var client = new IlivalidatorClient(channel, NullLogger<IlivalidatorClient>.Instance);
        var response = new ReplayedResponse<ValidateResponse>([new ValidateResponse { FileStart = new IlivalidatorFileStart { Type = IlivalidatorFileType.LogFile } }]);

        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => client.ReceiveResponseAsync(response, LogFile("log.log"), LogFile("log.xtf"), TestContext.CancellationToken));
    }

    [TestMethod]
    public async Task IlivalidatorResponseWithErrorStatusThrows()
    {
        var client = new IlivalidatorClient(channel, NullLogger<IlivalidatorClient>.Instance);
        var response = new ReplayedResponse<ValidateResponse>([], Aborted);

        var exception = await Assert.ThrowsExactlyAsync<RpcException>(() => client.ReceiveResponseAsync(response, LogFile("log.log"), LogFile("log.xtf"), TestContext.CancellationToken));
        Assert.AreEqual(StatusCode.Aborted, exception.StatusCode);
    }

    [TestMethod]
    public async Task Ili2GpkgResponseWithoutStatusThrows()
    {
        var client = new Ili2GpkgClient(channel, NullLogger<Ili2GpkgClient>.Instance);
        var response = new ReplayedResponse<ConvertResponse>([]);

        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => client.ReceiveResponseAsync(response, Ili2gpkgFileType.DbFile, LogFile("output.gpkg"), LogFile("log.log"), LogFile("log.xtf"), TestContext.CancellationToken));
    }

    [TestMethod]
    public async Task Ili2GpkgResponseWithErrorStatusThrows()
    {
        var client = new Ili2GpkgClient(channel, NullLogger<Ili2GpkgClient>.Instance);
        var response = new ReplayedResponse<ConvertResponse>([], Aborted);

        var exception = await Assert.ThrowsExactlyAsync<RpcException>(() => client.ReceiveResponseAsync(response, Ili2gpkgFileType.DbFile, LogFile("output.gpkg"), LogFile("log.log"), LogFile("log.xtf"), TestContext.CancellationToken));
        Assert.AreEqual(StatusCode.Aborted, exception.StatusCode);
    }

    [TestMethod]
    public async Task Ili2GpkgOutputThatCannotBeWrittenCompletelyThrowsAndIsDeleted()
    {
        var client = new Ili2GpkgClient(channel, NullLogger<Ili2GpkgClient>.Instance);
        var outputPath = Path.Combine(directory.FullName, "output.gpkg");
        var output = new Mock<IPipelineFile>();
        output.Setup(file => file.OpenWriteFileStream()).Returns(() => new DiskFullOnCloseStream(outputPath));
        var response = new ReplayedResponse<ConvertResponse>(
        [
            new ConvertResponse { Status = new StatusUpdate { Success = true } },
            new ConvertResponse { FileStart = new Ili2gpkgFileStart { Type = Ili2gpkgFileType.DbFile } },
            new ConvertResponse { Chunk = ByteString.CopyFromUtf8("partial GeoPackage") },
        ]);

        await Assert.ThrowsExactlyAsync<IOException>(() => client.ReceiveResponseAsync(response, Ili2gpkgFileType.DbFile, output.Object, LogFile("log.log"), LogFile("log.xtf"), TestContext.CancellationToken));
        Assert.IsFalse(File.Exists(outputPath), "A partial output must not stay behind as a result.");
    }

    [TestMethod]
    public async Task XtfDiffResponseWithoutStatusThrows()
    {
        var client = new XtfDiffClient(channel, NullLogger<XtfDiffClient>.Instance);
        var response = new ReplayedResponse<DiffResponse>([]);

        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => client.ReceiveResponseAsync(response, LogFile("diff.log"), LogFile("diff.json"), TestContext.CancellationToken));
    }

    [TestMethod]
    public async Task XtfDiffResponseWithErrorStatusThrows()
    {
        var client = new XtfDiffClient(channel, NullLogger<XtfDiffClient>.Instance);
        var response = new ReplayedResponse<DiffResponse>([], Aborted);

        var exception = await Assert.ThrowsExactlyAsync<RpcException>(() => client.ReceiveResponseAsync(response, LogFile("diff.log"), LogFile("diff.json"), TestContext.CancellationToken));
        Assert.AreEqual(StatusCode.Aborted, exception.StatusCode);
    }

    private PipelineFile LogFile(string name) => new(Path.Combine(directory.FullName, name), name);

    /// <summary>
    /// Replays the messages of a response, then ends it with <paramref name="error"/> like a gRPC error status, or
    /// without one.
    /// </summary>
    private sealed class ReplayedResponse<T>(IReadOnlyList<T> messages, RpcException? error = null) : IAsyncStreamReader<T>
    {
        private int position = -1;

        public T Current => messages[position];

        public Task<bool> MoveNext(CancellationToken cancellationToken)
        {
            if (position + 1 < messages.Count)
            {
                position++;
                return Task.FromResult(true);
            }

            return error is null ? Task.FromResult(false) : Task.FromException<bool>(error);
        }
    }

    /// <summary>
    /// A file stream that fails when it is closed, as on a full disk, where closing flushes the rest of the file.
    /// </summary>
    private sealed class DiskFullOnCloseStream(string path) : FileStream(path, FileMode.Create)
    {
        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();
            throw new IOException("There is not enough space on the disk.");
        }
    }
}
