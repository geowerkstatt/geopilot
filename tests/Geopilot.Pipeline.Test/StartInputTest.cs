using Geopilot.Pipeline.Config;
using Geopilot.Pipeline.Ilitools;
using Geopilot.Pipeline.Process;
using Geopilot.Pipeline.Processes.Matcher.FileMatcher;
using Geopilot.Pipeline.Processes.StartInputTest;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using System.Text;
using System.Text.Json.Nodes;
using YamlDotNet.Core;

namespace Geopilot.Pipeline.Test;

[TestClass]
public class StartInputTest
{
    private const string AnswerFileName = "previous.xtf";
    private const string AnswerContent = "previous state";
    private const string AnswerSha256 = "0f1e2d3c4b5a69788796a5b4c3d2e1f00f1e2d3c4b5a69788796a5b4c3d2e1f0";

    // The definition the load checks change one line at a time. Valid as it stands.
    private const string LoadDefinition = """
        processes:
          - id: file_matcher
            implementation: Geopilot.Pipeline.Processes.Matcher.FileMatcher.FileMatcherProcess
          - id: read_file
            implementation: Geopilot.Pipeline.Processes.StartInputTest.ReadFileTestProcess
          - id: text
            implementation: Geopilot.Pipeline.Processes.StartInputTest.TextTestProcess
        pipelines:
          - id: start_input_pipeline
            display_name:
              en: Start input
            start_inputs:
              - id: previous_state
                type: previous_delivery_asset_select
                display_name:
                  en: Previous state
                config:
                  fileExtensions:
                    - xtf
                  deliveringStep: matching
            steps:
              - id: matching
                display_name:
                  en: Matching
                process_id: file_matcher
                input:
                  files: "${upload()}"
                output_actions:
                  - property: MatchedFiles
                    actions:
                      - Delivery
              - id: comparison
                display_name:
                  en: Comparison
                process_id: read_file
                conditions:
                  pre:
                    skip_conditions:
                      - expression: "[start_input.previous_state] == null"
                input:
                  file: "${start_input(previous_state)}"
        """;

    // The example under Starteingaben in docs/pipeline/Pipelines.md. Change both together.
    private const string DocumentedDefinition = """
        processes:
          - id: xtf_matcher
            implementation: Geopilot.Pipeline.Processes.Matcher.XtfMatcher.XtfMatcherProcess
            default_config:
              fileExtensions:
                - xtf
          - id: xtf_diff
            implementation: Geopilot.Pipeline.Processes.XtfDiff.XtfDiffProcess
        pipelines:
          - id: xtf_diff_previous_delivery
            display_name:
              de: XTF-Vergleich mit einer früheren Lieferung
              en: XTF comparison with a previous delivery
            start_inputs:
              - id: previous_state
                type: previous_delivery_asset_select
                display_name:
                  de: Früherer Stand
                  en: Previous state
                  fr: État précédent
                  it: Stato precedente
                config:
                  fileExtensions:
                    - xtf
                  deliveringStep: xtf_matching
            steps:
              - id: xtf_matching
                display_name:
                  de: XTF-Zuordnung
                  en: XTF matching
                process_id: xtf_matcher
                input:
                  files: "${upload()}"
                output_actions:
                  - property: XtfFiles
                    actions:
                      - Delivery
              - id: comparison
                display_name:
                  de: Vergleich
                  en: Comparison
                process_id: xtf_diff
                conditions:
                  pre:
                    skip_conditions:
                      - expression: "[start_input.previous_state] == null"
                        message:
                          de: "Übersprungen, weil kein früherer Stand gewählt ist."
                          en: "Skipped because no previous state was selected."
                input:
                  oldXtf: "${start_input(previous_state)}"
                  newXtf: "${step_output(xtf_matching.XtfFiles)}"
                output_actions:
                  - property: Diff
                    actions:
                      - Download
        """;

    private const string RunDefinition = """
        processes:
          - id: file_matcher
            implementation: Geopilot.Pipeline.Processes.Matcher.FileMatcher.FileMatcherProcess
          - id: read_file
            implementation: Geopilot.Pipeline.Processes.StartInputTest.ReadFileTestProcess
          - id: overwrite_file
            implementation: Geopilot.Pipeline.Processes.StartInputTest.OverwriteFileTestProcess
        pipelines:
          - id: copies
            display_name:
              en: Copies
            start_inputs:
              - id: previous_state
                type: previous_delivery_asset_select
                display_name:
                  en: Previous state
            steps:
              - id: read_before
                display_name:
                  en: Read before
                process_id: read_file
                input:
                  file: "${start_input(previous_state)}"
              - id: overwrite
                display_name:
                  en: Overwrite
                process_id: overwrite_file
                input:
                  file: "${start_input(previous_state)}"
              - id: read_after
                display_name:
                  en: Read after
                process_id: read_file
                input:
                  file: "${start_input(previous_state)}"
          - id: list
            display_name:
              en: List
            start_inputs:
              - id: previous_state
                type: previous_delivery_asset_select
                display_name:
                  en: Previous state
            steps:
              - id: matching
                display_name:
                  en: Matching
                process_id: file_matcher
                input:
                  files:
                    - "${upload()}"
                    - "${start_input(previous_state)}"
          - id: skip
            display_name:
              en: Skip
            start_inputs:
              - id: previous_state
                type: previous_delivery_asset_select
                display_name:
                  en: Previous state
            steps:
              - id: comparison
                display_name:
                  en: Comparison
                process_id: read_file
                conditions:
                  pre:
                    skip_conditions:
                      - expression: "[start_input.previous_state] == null"
                input:
                  file: "${start_input(previous_state)}"
        """;

    private string testDirectory;
    private PipelineProcessFactory pipelineProcessFactory;
    private Mock<ILoggerFactory> loggerFactoryMock;
    private int answerOpenCount;

    [TestInitialize]
    public void SetUp()
    {
        // A directory of its own, because the tests of this assembly run in parallel.
        testDirectory = Path.Combine(Path.GetTempPath(), nameof(StartInputTest), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(testDirectory);

        var pipelineOptionsMock = new Mock<IOptions<PipelineOptions>>();
        pipelineOptionsMock.SetupGet(o => o.Value).Returns(new PipelineOptions
        {
            Definition = string.Empty,
            ProcessConfigs = new Dictionary<string, Parameterization>(),
        });

        var loggerMock = new Mock<ILogger>();
        loggerFactoryMock = new Mock<ILoggerFactory>();
        loggerFactoryMock.Setup(f => f.CreateLogger(It.IsAny<string>())).Returns(loggerMock.Object);

        var ilitoolsOptionsMock = new Mock<IOptions<IlitoolsOptions>>();
        ilitoolsOptionsMock.SetupGet(o => o.Value).Returns(new IlitoolsOptions { IlitoolsWrapperAddress = "http://localhost:5555" });

        pipelineProcessFactory = new PipelineProcessFactory(pipelineOptionsMock.Object, ilitoolsOptionsMock.Object, loggerFactoryMock.Object);
    }

    [TestCleanup]
    public void Cleanup()
    {
        pipelineProcessFactory?.Dispose();
        if (Directory.Exists(testDirectory))
            Directory.Delete(testDirectory, recursive: true);
    }

    [TestMethod]
    public async Task RunGivesEachStepItsOwnCopyOfTheAnswer()
    {
        using var pipeline = CreatePipeline("copies");

        var context = await pipeline.Run([], Answers(CountingAnswer()), CancellationToken.None);

        Assert.AreEqual(AnswerContent, ResultOf(context, "read_before").Content);
        Assert.AreEqual(OverwriteFileTestProcess.NewContent, ResultOf(context, "overwrite").Content);
        Assert.AreEqual(AnswerContent, ResultOf(context, "read_after").Content, "A step that changes its copy leaves the file of the next step unchanged.");
        Assert.IsTrue(pipeline.Steps.All(step => step.State == StepState.Success));
        Assert.IsTrue(new[] { "read_before", "overwrite", "read_after" }.All(stepId => ResultOf(context, stepId).FileName == AnswerFileName));
        Assert.AreEqual(1, answerOpenCount, "The file is fetched once and copied for each step from there.");
    }

    [TestMethod]
    public async Task RunRecordsTheAnswerAsInputOfEachStepThatReadsIt()
    {
        using var pipeline = CreatePipeline("copies");
        var recorded = RecordInputs(pipeline);

        await pipeline.Run([], Answers(CountingAnswer()), CancellationToken.None);

        var expected = new StepInput("file", InputOrigin.StartInput, "previous_state", InputKind.File, FileName: AnswerFileName, Size: AnswerContent.Length, Sha256: AnswerSha256, FromUpload: false);
        Assert.HasCount(3, recorded);
        foreach (var (stepId, inputs) in recorded)
            CollectionAssert.AreEqual(new[] { expected }, inputs.ToList(), $"inputs of step {stepId}");
    }

    [TestMethod]
    public async Task RunWithoutAnswerBindsNullToANullableParameterAndFailsOnAnotherOne()
    {
        using var pipeline = CreatePipeline("copies");
        var recorded = RecordInputs(pipeline);
        var results = new Dictionary<string, StepResult>();
        pipeline.OnStepCompleted = (step, result, _) =>
        {
            results[step.Id] = result;
            return Task.CompletedTask;
        };

        await Assert.ThrowsAsync<Exception>(() => pipeline.Run([], CancellationToken.None));

        var readBefore = pipeline.Steps[0];
        Assert.AreEqual(StepState.Success, readBefore.State);
        Assert.IsNull(((FileTestResult?)results["read_before"].Result)?.FileName, "The nullable parameter gets null.");
        CollectionAssert.AreEqual(
            new[] { new StepInput("file", InputOrigin.StartInput, "previous_state", InputKind.Absent) },
            recorded["read_before"].ToList());

        var overwrite = pipeline.Steps[1];
        Assert.AreEqual(StepState.Error, overwrite.State);
        Assert.Contains("references start input 'previous_state', which has no answer", overwrite.ErrorMessage ?? string.Empty);
        Assert.AreEqual(StepState.Pending, pipeline.Steps[2].State);
    }

    [TestMethod]
    public async Task RunFailsTheStepThatReadsADeletedAsset()
    {
        const string reason = "The asset no longer exists.";
        var deletedAnswer = new StartInputFileAnswer(AnswerFileName, _ => Task.FromException<Stream>(new FileNotFoundException(reason)));
        using var pipeline = CreatePipeline("copies");

        await Assert.ThrowsAsync<Exception>(() => pipeline.Run([], Answers(deletedAnswer), CancellationToken.None));

        var readBefore = pipeline.Steps[0];
        Assert.AreEqual(StepState.Error, readBefore.State);
        Assert.Contains(reason, readBefore.ErrorMessage ?? string.Empty);
    }

    [TestMethod]
    public async Task RunRejectsAnAnswerToAStartInputThePipelineDoesNotDeclare()
    {
        using var pipeline = CreatePipeline("copies");

        var answers = new Dictionary<string, StartInputAnswer> { ["other"] = CountingAnswer() };
        var exception = await Assert.ThrowsAsync<ArgumentException>(() => pipeline.Run([], answers, CancellationToken.None));

        Assert.Contains("<other>", exception.Message);
        Assert.IsTrue(pipeline.Steps.All(step => step.State == StepState.Pending), "No step runs.");
        Assert.AreEqual(0, answerOpenCount);
    }

    [TestMethod]
    public async Task RunRejectsAnAnswerThatIsNull()
    {
        using var pipeline = CreatePipeline("copies");

        var answers = new Dictionary<string, StartInputAnswer> { ["previous_state"] = null! };
        var exception = await Assert.ThrowsAsync<ArgumentException>(() => pipeline.Run([], answers, CancellationToken.None));

        Assert.Contains("<previous_state>", exception.Message);
        Assert.IsTrue(pipeline.Steps.All(step => step.State == StepState.Pending), "No step runs.");
    }

    [TestMethod]
    [DataRow(true, new[] { "upload.xtf", AnswerFileName }, DisplayName = "With answer")]
    [DataRow(false, new[] { "upload.xtf" }, DisplayName = "Without answer")]
    public async Task RunDropsAStartInputWithoutAnswerFromAList(bool answered, string[] expectedFileNames)
    {
        using var pipeline = CreatePipeline("list");
        var answers = answered ? Answers(CountingAnswer()) : new Dictionary<string, StartInputAnswer>();

        var context = await pipeline.Run([Upload("upload.xtf")], answers, CancellationToken.None);

        var matchedFiles = ((FileMatcherResult?)context.StepResults["matching"].Result)?.MatchedFiles ?? [];
        CollectionAssert.AreEqual(expectedFileNames, matchedFiles.Select(file => file.OriginalFileName).ToList());
    }

    [TestMethod]
    public async Task RunSkipsTheStepWhoseConditionSeesNoAnswer()
    {
        using var pipeline = CreatePipeline("skip");

        await pipeline.Run([], new Dictionary<string, StartInputAnswer>(), CancellationToken.None);

        var comparison = pipeline.Steps.Single();
        Assert.AreEqual(StepState.Skipped, comparison.State);
        var evaluation = comparison.ConditionEvaluations.Single();
        Assert.IsTrue(evaluation.Matched);
        Assert.IsNull(evaluation.Parameters["start_input.previous_state"]);
    }

    [TestMethod]
    public async Task RunFetchesTheAnswerOnlyWhenTheProcessReadsIt()
    {
        using var pipeline = CreatePipeline("skip");
        var opensBeforeProcess = -1;
        pipeline.OnStepInputsBound = (_, _, _) =>
        {
            opensBeforeProcess = answerOpenCount;
            return Task.CompletedTask;
        };

        var context = await pipeline.Run([], Answers(CountingAnswer()), CancellationToken.None);

        Assert.AreEqual(0, opensBeforeProcess, "Neither the condition nor binding the input fetches the file.");
        Assert.AreEqual(1, answerOpenCount);
        Assert.AreEqual(AnswerContent, ResultOf(context, "comparison").Content);
        var evaluation = pipeline.Steps.Single().ConditionEvaluations.Single();
        Assert.IsFalse(evaluation.Matched);
        Assert.AreEqual(AnswerFileName, evaluation.Parameters["start_input.previous_state"], "A file renders as its file name.");
    }

    [TestMethod]
    public async Task TheNextReaderFetchesAgainAfterACancelledFetch()
    {
        var answer = new StartInputFileAnswer(AnswerFileName, cancellationToken =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return OpenAnswerAsync(cancellationToken);
        });
        var file = new StartInputFile(answer, Path.Combine(testDirectory, "fetched"));

        await Assert.ThrowsAsync<OperationCanceledException>(() => file.GetLocalPathAsync(new CancellationToken(canceled: true)));
        var path = await file.GetLocalPathAsync(CancellationToken.None);

        Assert.AreEqual(AnswerContent, await File.ReadAllTextAsync(path));
    }

    [TestMethod]
    [DataRow(LoadDefinition, DisplayName = "Definition of the load checks")]
    [DataRow(DocumentedDefinition, DisplayName = "Example of the documentation")]
    [DataRow(RunDefinition, DisplayName = "Definition of the run tests")]
    public void ValidateDefinitionAcceptsStartInputs(string definition)
    {
        var result = CreatePipelineFactory(definition).ValidateDefinition();

        Assert.IsTrue(result.IsValid, result.ErrorMessage);
    }

    [TestMethod]
    [DataRow("          deliveringStep: matching\n", "          deliveringStep: matching\n      - id: previous_state\n        type: previous_delivery_asset_select\n        display_name:\n          en: Previous state again\n", "Duplicate Id found: previous_state.", DisplayName = "Duplicate id")]
    [DataRow("      - id: previous_state\n        type:", "      - type:", "Start Input ID is required.", DisplayName = "No id")]
    [DataRow("      - id: previous_state\n        type:", "      - id: previous-state\n        type:", "A start input id consists of lowercase letters, digits and '_'", DisplayName = "Id a condition cannot read")]
    [DataRow("        type: previous_delivery_asset_select\n", "", "Start Input Type is required.", DisplayName = "No type")]
    [DataRow("type: previous_delivery_asset_select", "type: 5", "Start Input Type is unknown.", DisplayName = "Number that names no type")]
    [DataRow("        display_name:\n          en: Previous state\n", "", "Start Input Display Name is required.", DisplayName = "No display name")]
    [DataRow("            - xtf", "            - .xtf", "start input 'previous_state': fileExtensions contains '.xtf'.", DisplayName = "Extension with a dot")]
    [DataRow("            - xtf", "            - \"\"", "start input 'previous_state': fileExtensions contains ''.", DisplayName = "Empty extension")]
    [DataRow("deliveringStep: matching", "deliveringStep: validation", "start input 'previous_state': deliveringStep 'validation' is not a step of the pipeline.", DisplayName = "Unknown delivering step")]
    [DataRow("deliveringStep: matching", "deliveringStep: comparison", "start input 'previous_state': deliveringStep 'comparison' adds no files to the delivery.", DisplayName = "Delivering step without delivery")]
    [DataRow("${start_input(previous_state)}", "${start_input(other)}", "input 'file' references start input 'other', which the pipeline does not declare under start_inputs.", DisplayName = "Undeclared start input in an input")]
    [DataRow("[start_input.previous_state]", "[start_input.other]", "parameter 'start_input.other' is not valid", DisplayName = "Undeclared start input in a condition")]
    [DataRow("${start_input(previous_state)}", "${start_input(previous state)}", "Reference '${start_input(previous state)}' must be of the form ${start_input(id)} with exactly one id.", DisplayName = "Malformed reference")]
    [DataRow("      - id: comparison", "      - id: start_input", "no step may have the id 'start_input'", DisplayName = "Step with the id start_input")]
    [DataRow("file: \"${start_input(previous_state)}\"", "file: \"${upload()}\"", "start input 'previous_state': no step reads it.", DisplayName = "Start input only a condition names")]
    [DataRow("process_id: read_file", "process_id: text", "Input for parameter 'file' of type <PipelineFile> cannot be converted to <String>.", DisplayName = "Parameter that takes no file")]
    public void ValidateDefinitionRejectsAnInvalidStartInput(string oldText, string newText, string expectedError)
    {
        var result = CreatePipelineFactory(Change(LoadDefinition, oldText, newText)).ValidateDefinition();

        Assert.IsFalse(result.IsValid);
        Assert.Contains(expectedError, result.ErrorMessage ?? string.Empty);
    }

    [TestMethod]
    public void LoadingRejectsAnUnknownStartInputType()
    {
        var definition = Change(LoadDefinition, "type: previous_delivery_asset_select", "type: previous_delivery");

        var exception = Assert.Throws<YamlException>(() => CreatePipelineFactory(definition));
        Assert.Contains("previous_delivery", exception.InnerException?.Message ?? string.Empty);
    }

    [TestMethod]
    [DataRow("fileExtensions:", "file_extensions:", "file_extensions", DisplayName = "Key not in camel case")]
    [DataRow("          deliveringStep: matching\n", "          deliveringStep: matching\n          iliModels:\n            - SO_Nutzungsplanung\n", "iliModels", DisplayName = "Key of another type")]
    public void LoadingRejectsAConfigKeyTheTypeDoesNotHave(string oldText, string newText, string unknownKey)
    {
        var definition = Change(LoadDefinition, oldText, newText);

        var exception = Assert.Throws<YamlException>(() => PipelineFactory.Builder().Yaml(definition));

        Assert.Contains(unknownKey, exception.ToString());
    }

    [TestMethod]
    public void GetDefinitionSnapshotJsonKeepsTheStartInputsAsWritten()
    {
        var json = JsonNode.Parse(CreatePipelineFactory(LoadDefinition).GetDefinitionSnapshotJson("start_input_pipeline"));

        var startInput = json?["pipelines"]?[0]?["start_inputs"]?[0];
        Assert.AreEqual("previous_state", startInput?["id"]?.GetValue<string>());
        Assert.AreEqual("previous_delivery_asset_select", startInput?["type"]?.GetValue<string>());
        Assert.AreEqual("xtf", startInput?["config"]?["fileExtensions"]?[0]?.GetValue<string>());
        Assert.AreEqual("matching", startInput?["config"]?["deliveringStep"]?.GetValue<string>());
    }

    private static string Change(string definition, string oldText, string newText)
    {
        // Raw string literals take the line endings of the checkout.
        var normalized = definition.ReplaceLineEndings("\n");
        Assert.AreEqual(1, normalized.Split(oldText).Length - 1, $"'{oldText}' must occur exactly once in the definition.");
        return normalized.Replace(oldText, newText, StringComparison.Ordinal);
    }

    private static Dictionary<string, StartInputAnswer> Answers(StartInputAnswer answer) => new() { ["previous_state"] = answer };

    private static FileTestResult ResultOf(PipelineContext context, string stepId) =>
        context.StepResults[stepId].Result as FileTestResult ?? throw new InvalidOperationException($"step {stepId} has no result.");

    private static Dictionary<string, IReadOnlyList<StepInput>> RecordInputs(IPipeline pipeline)
    {
        var recorded = new Dictionary<string, IReadOnlyList<StepInput>>();
        pipeline.OnStepInputsBound = (step, inputs, _) =>
        {
            recorded[step.Id] = inputs;
            return Task.CompletedTask;
        };
        return recorded;
    }

    private StartInputFileAnswer CountingAnswer() => new(AnswerFileName, OpenAnswerAsync, AnswerContent.Length, AnswerSha256);

    private Task<Stream> OpenAnswerAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref answerOpenCount);
        return Task.FromResult<Stream>(new MemoryStream(Encoding.UTF8.GetBytes(AnswerContent)));
    }

    private PipelineFile Upload(string fileName)
    {
        var path = Path.Combine(testDirectory, fileName);
        File.WriteAllText(path, "uploaded");
        return new PipelineFile(path, fileName);
    }

    private IPipeline CreatePipeline(string pipelineId) => CreatePipelineFactory(RunDefinition).CreatePipeline(pipelineId, Guid.NewGuid());

    private PipelineFactory CreatePipelineFactory(string definition) => PipelineFactory
        .Builder()
        .Yaml(definition)
        .PipelineProcessFactory(pipelineProcessFactory)
        .LoggerFactory(loggerFactoryMock.Object)
        .PipelineTempDirectory(Path.Combine(testDirectory, "pipeline"))
        .Build();
}
