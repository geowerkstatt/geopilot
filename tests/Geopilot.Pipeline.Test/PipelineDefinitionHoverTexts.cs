namespace Geopilot.Pipeline.Test;

/// <summary>
/// The hover texts of <c>docs/pipeline/pipeline-definition.schema.json</c>, written for those who write pipeline
/// definitions. Keyed by type and member, such as <c>StepConfig.ProcessId</c> or <c>OutputAction.Delivery</c>, and for
/// the suggested languages of a localized text by language code, such as <c>LocalizedText.de</c>.
/// </summary>
internal static class PipelineDefinitionHoverTexts
{
    internal static readonly IReadOnlyDictionary<string, string> ByMember = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["PipelineProcessConfig.Processes"] = "The processes the steps of all pipelines can run. A step references a process by its id.",
        ["PipelineProcessConfig.Pipelines"] = "The pipelines a mandate can choose. A pipeline runs its steps one after the other.",
        ["PipelineProcessConfig.Channels"] = "Optional. The channels the reactions under reaction_sets can use. A reaction references a channel by its id.",
        ["PipelineProcessConfig.ReactionSets"] = "Optional. Named sets of reactions that run once a delivery can no longer be withdrawn. A mandate chooses one set by its id.",

        ["ProcessConfig.Id"] = "Unique id of the process. Steps reference it in process_id.",
        ["ProcessConfig.Implementation"] = "Full class name of the process: one shipped with geopilot or one from a plugin loaded through Pipeline:Plugins.",
        ["ProcessConfig.DefaultConfig"] = "Optional default configuration of the process, keyed by the names of its constructor parameters. A step can overwrite these keys in process_config_overwrites. The documentation of the process lists its parameters.",

        ["PipelineConfig.Id"] = "Unique id of the pipeline. A mandate references the pipeline by this id.",
        ["PipelineConfig.DisplayName"] = "Name of the pipeline in the user interface, one text per language code.",
        ["PipelineConfig.StartInputs"] = "Optional. What the pipeline needs at the start of a processing that comes neither from the upload nor from the definition, such as a file of an earlier delivery. A step reads a start input with ${start_input(id)}.",
        ["PipelineConfig.Steps"] = "The steps of the pipeline, run in the order listed.",

        ["StartInputConfig.Id"] = "Id of the start input, unique within the pipeline. Steps read it with ${start_input(id)}, conditions reference it as [start_input.id]. Lowercase letters, digits and '_', starting with a letter or digit, at most 128 characters.",
        ["StartInputConfig.Type"] = "Type of the start input. previous_delivery_asset_select: before the start, the supplier selects a file of an earlier delivery to the same mandate, or nothing. Without a selection the start input has no value.",
        ["StartInputConfig.DisplayName"] = "Name of the start input in the user interface, one text per language code. It tells the supplier what the selection is for.",
        ["StartInputConfig.Config"] = "Optional. Filters for the files that can be selected. All filters apply together, and an empty filter restricts nothing.",

        ["PreviousDeliveryAssetSelectConfig.FileExtensions"] = "Optional. The allowed file extensions without the leading dot, such as xtf. Case is ignored.",
        ["PreviousDeliveryAssetSelectConfig.DeliveringStep"] = "Optional. Id of a step of this pipeline with the output action Delivery. Only files this step delivered can be selected, even if the earlier delivery ran another pipeline. Deliveries made before geopilot kept recordings drop out.",

        ["StepConfig.Id"] = "Id of the step, unique within the pipeline and not start_input. Inputs of later steps and conditions of this and later steps reference its outputs by it.",
        ["StepConfig.DisplayName"] = "Name of the step in the user interface, one text per language code.",
        ["StepConfig.ProcessId"] = "Id of the process under processes that this step runs.",
        ["StepConfig.ProcessConfigOverwrites"] = "Optional. Overwrites keys of the default_config of the process for this step. Only keys the default_config defines can be overwritten.",
        ["StepConfig.Input"] = "Optional. Maps the parameters of the run method of the process to their values: a literal, ${upload()}, ${step_output(stepId.PropertyName)} of an earlier step, ${file(path)} from the resources directory, ${start_input(id)} of a start input of the pipeline, or a list of these.",
        ["StepConfig.OutputActions"] = "Optional. Assigns actions such as Download or Delivery to result properties of the process. Later steps can use every result property without it being listed here.",
        ["StepConfig.Conditions"] = "Optional. Conditions evaluated before (pre) and after (post) the step runs.",

        ["OutputActionConfig.Property"] = "Name of the result property of the process (PascalCase) the actions apply to.",
        ["OutputActionConfig.Actions"] = "The actions for this property.",

        ["OutputAction.Download"] = "Offers the file or files for download once the step is done. The step fails if the value is null.",
        ["OutputAction.Delivery"] = "Adds the file or files to the delivery at the end of the pipeline, if delivery is possible. Nothing is added if the value is null.",
        ["OutputAction.StatusMessage"] = "Shows the value, a localized text, as the status message of the step. At most one property per step.",
        ["OutputAction.Visualization"] = "Shows the value as a visualization once the step is done. Only processes shipped with geopilot provide one.",

        ["PipelineStepConditionsConfig.Pre"] = "Conditions evaluated before the step runs. They can skip the step or fail it.",
        ["PipelineStepConditionsConfig.Post"] = "Conditions evaluated after the step ran. They decide whether it fails, restricts delivery, warns or succeeds.",

        ["PipelineStepPreConditionConfig.SkipConditions"] = "If any of these conditions is true, the step is skipped. A skipped step counts as successful and provides no outputs.",
        ["PipelineStepPreConditionConfig.FailConditions"] = "If any of these conditions is true, the step fails without running and the pipeline stops. Evaluated before skip_conditions.",

        ["PipelineStepPostConditionConfig.FailConditions"] = "If any of these conditions is true, the step fails and the pipeline stops.",
        ["PipelineStepPostConditionConfig.WarnConditions"] = "If no fail or restrict delivery condition is true and any of these is, the step ends with a warning. The pipeline continues and delivery stays possible.",
        ["PipelineStepPostConditionConfig.RestrictDeliveryConditions"] = "If no fail condition is true and any of these is, the step restricts delivery. The pipeline continues, but its data cannot be delivered.",

        ["ConditionConfig.Id"] = "Optional stable id of the condition. The recording keeps it with the result of the condition. Unique within the step.",
        ["ConditionConfig.Expression"] = "NCalc expression that evaluates to true or false. It references outputs of steps as [stepId.PropertyName] and start inputs as [start_input.id].",
        ["ConditionConfig.Message"] = "Optional status message of the step if the condition is true, one text per language code.",

        ["ChannelConfig.Id"] = "Unique id of the channel. Reactions reference it in channel_id.",
        ["ChannelConfig.Implementation"] = "Full class name of the channel, one of the channels shipped with geopilot.",
        ["ChannelConfig.DefaultConfig"] = "Optional default configuration of the channel, keyed by the names of its constructor parameters. A reaction can overwrite these keys in channel_config_overwrites. The documentation of the channel lists its parameters.",

        ["ReactionSetConfig.Id"] = "Unique id of the reaction set, which a mandate references. Lowercase letters, digits, '_' and '-', starting with a letter or digit, at most 128 characters.",
        ["ReactionSetConfig.DisplayName"] = "Name under which the administration offers the set to a mandate, one text per language code.",
        ["ReactionSetConfig.Transfers"] = "Optional. Reactions that forward the delivery. Once all of them succeeded, the delivery counts as forwarded. A set needs at least one reaction in transfers or notifications.",
        ["ReactionSetConfig.Notifications"] = "Optional. Reactions that report on the delivery once it is forwarded. They never change its state. A set needs at least one reaction in transfers or notifications.",

        ["ReactionConfig.Id"] = "Id of the reaction, unique across all reaction sets. Same rules as the id of a reaction set.",
        ["ReactionConfig.DisplayName"] = "Name of the reaction in the administration, one text per language code.",
        ["ReactionConfig.ChannelId"] = "Id of the channel under channels that runs this reaction.",
        ["ReactionConfig.ChannelConfigOverwrites"] = "Optional. Overwrites keys of the default_config of the channel for this reaction. Only keys the default_config defines can be overwritten.",
        ["ReactionConfig.MandateConfig"] = "Optional. Values the mandate supplies to the channel. Only parameters the channel offers as mandate values qualify.",

        ["MandateConfigEntry.Key"] = "Name of the channel parameter that takes the value.",
        ["MandateConfigEntry.DisplayName"] = "Label of the field in the administration, one text per language code.",

        ["LocalizedText.de"] = "The text in German.",
        ["LocalizedText.fr"] = "The text in French.",
        ["LocalizedText.it"] = "The text in Italian.",
        ["LocalizedText.en"] = "The text in English.",
    };
}
