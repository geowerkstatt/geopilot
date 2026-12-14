using Geopilot.Api.Models;

namespace Geopilot.Api.Services;

/// <summary>
/// Checks the delivery fields against the evaluation the mandate configures for each of them. Shared by the
/// creation itself and by the machine delivery resource, which applies the same rules up front so a caller
/// learns about a missing field before it uploads anything.
/// </summary>
public static class DeliveryFieldValidator
{
    /// <summary>
    /// Validates the fields for the mandate.
    /// </summary>
    /// <param name="mandate">The mandate whose evaluation rules apply.</param>
    /// <param name="fields">The fields the caller supplied.</param>
    /// <param name="visibleDeliveries">The deliveries of the mandate the supplier sees, see
    /// <see cref="ContextExtensions.FilterDeliveriesVisibleTo"/>. The precursor must be one of them, and a required
    /// precursor applies only once there is one: the first delivery of a series has none.</param>
    /// <returns>The violated rules keyed by field name, empty when all fields are acceptable.</returns>
    public static Dictionary<string, string[]> Validate(Mandate mandate, DeliveryFields fields, IReadOnlyCollection<Delivery> visibleDeliveries)
    {
        ArgumentNullException.ThrowIfNull(mandate);
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(visibleDeliveries);

        var errors = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        void AddError(string field, string message)
        {
            if (!errors.TryGetValue(field, out var messages))
            {
                messages = new List<string>();
                errors[field] = messages;
            }

            messages.Add(message);
        }

        if (mandate.EvaluatePrecursorDelivery == FieldEvaluationType.NotEvaluated && fields.PrecursorDeliveryId.HasValue)
        {
            AddError(nameof(fields.PrecursorDeliveryId), "Precursor delivery is not allowed for this mandate.");
        }
        else if (mandate.EvaluatePrecursorDelivery == FieldEvaluationType.Required && !fields.PrecursorDeliveryId.HasValue && visibleDeliveries.Count > 0)
        {
            AddError(nameof(fields.PrecursorDeliveryId), "Precursor delivery is required for this mandate.");
        }

        // A delivery the supplier does not see gets the same answer as one that does not exist, which keeps it hidden.
        if (fields.PrecursorDeliveryId is int precursorId && !visibleDeliveries.Any(d => d.Id == precursorId))
        {
            AddError(nameof(fields.PrecursorDeliveryId), "Precursor delivery not found.");
        }

        if (mandate.EvaluatePartial == FieldEvaluationType.NotEvaluated && fields.PartialDelivery.HasValue)
        {
            AddError(nameof(fields.PartialDelivery), "Partial delivery is not allowed for this mandate.");
        }
        else if (mandate.EvaluatePartial == FieldEvaluationType.Required && !fields.PartialDelivery.HasValue)
        {
            AddError(nameof(fields.PartialDelivery), "Partial delivery is required for this mandate.");
        }

        if (mandate.EvaluateComment == FieldEvaluationType.NotEvaluated && !string.IsNullOrWhiteSpace(fields.Comment))
        {
            AddError(nameof(fields.Comment), "Comment is not allowed for this mandate.");
        }
        else if (mandate.EvaluateComment == FieldEvaluationType.Required && string.IsNullOrWhiteSpace(fields.Comment))
        {
            AddError(nameof(fields.Comment), "Comment is required for this mandate.");
        }

        foreach (var (key, messages) in MetadataFieldValidator.CheckValues(mandate.MetadataFields, fields.Metadata).Errors)
        {
            foreach (var message in messages)
            {
                AddError(key, message);
            }
        }

        return errors.ToDictionary(e => e.Key, e => e.Value.ToArray(), StringComparer.Ordinal);
    }
}
