using Geopilot.Pipeline.Config;
using System.ComponentModel.DataAnnotations;

namespace Geopilot.Pipeline.Validation;

/// <summary>
/// Checks the start inputs of a pipeline against its steps: no step has the id <c>start_input</c>, every
/// <c>${start_input(id)}</c> in a step input names a declared start input, a step input reads every start input,
/// and the configuration of each start input fits the pipeline. A start input that only a condition names is
/// rejected, because nothing would read the answer.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
internal sealed class ValidStartInputsAttribute : ValidationAttribute
{
    protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
    {
        if (value is not PipelineConfig pipeline)
        {
            return new ValidationResult("validation object is not of type PipelineConfig");
        }

        var steps = pipeline.Steps ?? new List<StepConfig>();
        var startInputs = pipeline.StartInputs ?? new List<StartInputConfig>();
        var declaredIds = startInputs.Select(startInput => startInput.Id).ToHashSet(StringComparer.Ordinal);

        var errorMessages = new List<string>();
        if (steps.Any(step => step.Id == StartInputConfig.Keyword))
            errorMessages.Add($"Pipeline '{pipeline.Id}': no step may have the id '{StartInputConfig.Keyword}', conditions use it for start inputs.");

        var readIds = new HashSet<string>(StringComparer.Ordinal);
        var allInputsCompile = true;
        foreach (var step in steps)
        {
            if (!TryGetStartInputReferences(step, out var references))
            {
                allInputsCompile = false;
                continue;
            }

            foreach (var (parameterName, id) in references)
            {
                readIds.Add(id);
                if (!declaredIds.Contains(id))
                    errorMessages.Add($"Pipeline '{pipeline.Id}', step '{step.Id}': input '{parameterName}' references start input '{id}', which the pipeline does not declare under start_inputs.");
            }
        }

        foreach (var startInput in startInputs)
        {
            // ValidStepInputReferenceAttribute reports an input that does not compile, and that input may read the start input.
            if (allInputsCompile && !readIds.Contains(startInput.Id))
                errorMessages.Add($"Pipeline '{pipeline.Id}', start input '{startInput.Id}': no step reads it. A step reads it as input with ${{start_input({startInput.Id})}}, a condition alone does not.");

            errorMessages.AddRange(GetConfigErrorMessages(pipeline.Id, startInput, steps));
        }

        return errorMessages.Count > 0
            ? new ValidationResult(string.Join(Environment.NewLine, errorMessages))
            : ValidationResult.Success;
    }

    private static bool TryGetStartInputReferences(StepConfig step, out List<(string ParameterName, string Id)> references)
    {
        references = new List<(string ParameterName, string Id)>();
        if (step.Input is null)
            return true;

        IReadOnlyDictionary<string, InputValue> compiledInput;
        try
        {
            compiledInput = InputCompiler.Compile(step.Input);
        }
        catch (InputCompilationException)
        {
            return false;
        }

        foreach (var (parameterName, inputValue) in compiledInput)
        {
            IReadOnlyList<InputValue> items = inputValue is InputValue.Sequence sequence ? sequence.Items : [inputValue];
            references.AddRange(items.OfType<InputValue.StartInputReference>().Select(reference => (parameterName, reference.Id)));
        }

        return true;
    }

    private static IEnumerable<string> GetConfigErrorMessages(string pipelineId, StartInputConfig startInput, List<StepConfig> steps)
    {
        if (startInput.Config is not { } config)
            yield break;

        var prefix = $"Pipeline '{pipelineId}', start input '{startInput.Id}'";
        foreach (var extension in config.FileExtensions ?? [])
        {
            if (string.IsNullOrWhiteSpace(extension) || extension.StartsWith('.'))
                yield return $"{prefix}: fileExtensions contains '{extension}'. Write each extension without the leading dot, such as 'xtf'.";
        }

        if (config.DeliveringStep is { } deliveringStepId)
        {
            // Without a delivering step that adds files to the delivery, nothing could ever be selected.
            var deliveringStep = steps.FirstOrDefault(step => step.Id == deliveringStepId);
            if (deliveringStep is null)
                yield return $"{prefix}: deliveringStep '{deliveringStepId}' is not a step of the pipeline.";
            else if (!AddsToDelivery(deliveringStep))
                yield return $"{prefix}: deliveringStep '{deliveringStepId}' adds no files to the delivery. One of its output_actions needs the action Delivery.";
        }
    }

    private static bool AddsToDelivery(StepConfig step) =>
        step.OutputActions?.Any(outputAction => outputAction.Actions?.Contains(OutputAction.Delivery) == true) == true;
}
