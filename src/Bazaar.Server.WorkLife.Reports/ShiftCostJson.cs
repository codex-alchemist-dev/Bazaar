using System.Text.Json;

namespace Bazaar.Server.WorkLife.Reports;

/// <summary>Writes a <see cref="ShiftCostReport"/> as JSON by hand, so the module stays AOT-safe. A figure that is unavailable is <c>null</c> with its reason beside it.</summary>
internal static class ShiftCostJson
{
    public static byte[] Write(ShiftCostReport report)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteString("fromUtc", report.FromUtc);
            json.WriteString("untilUtc", report.UntilUtc);
            json.WriteString("costBasis", report.CostBasis);
            if (report.CostBasisReason is { } basisReason)
            {
                json.WriteString("costBasisReason", basisReason);
            }
            else
            {
                json.WriteNull("costBasisReason");
            }

            json.WriteString("hourAttribution", report.HourAttribution);
            json.WriteBoolean("isEmpty", report.IsEmpty);
            json.WriteStartArray("notes");
            foreach (var note in report.Notes)
            {
                json.WriteStringValue(note);
            }

            json.WriteEndArray();
            WriteBody(json, "totals", report.Body);
            json.WriteStartArray("arms");
            foreach (var arm in report.Arms)
            {
                json.WriteStartObject();
                json.WriteString("label", arm.Label);
                json.WriteStartArray("shiftConfigs");
                foreach (var config in arm.ShiftConfigs)
                {
                    json.WriteStringValue(config);
                }

                json.WriteEndArray();
                WriteBody(json, "totals", arm.Body);
                if (arm.Guardrails is { } g)
                {
                    json.WriteStartObject("guardrails");
                    Number(json, "ciPassRate", (decimal?)g.CiPassRate);
                    Number(json, "revertRate", (decimal?)g.RevertRate);
                    Number(json, "ownerRejectionRate", (decimal?)g.OwnerRejectionRate);
                    json.WriteEndObject();
                }
                else
                {
                    json.WriteNull("guardrails");
                }

                json.WriteEndObject();
            }

            json.WriteEndArray();
            if (report.Comparison is { } c)
            {
                json.WriteStartObject("comparison");
                json.WriteString("verdict", c.Verdict);
                json.WriteString("reason", c.Reason);
                json.WriteNumber("costBarPct", c.CostBarPct);
                Number(json, "costPerAcceptedItemDropPct", c.CostPerAcceptedItemDropPct);
                Number(json, "costPerShiftChangePct", c.CostPerShiftChangePct);
                json.WriteNumber("guardrailTolerancePct", c.GuardrailTolerancePct);
                json.WriteStartArray("guardrails");
                foreach (var guard in c.Guardrails)
                {
                    json.WriteStartObject();
                    json.WriteString("name", guard.Name);
                    Number(json, "control", guard.Control);
                    Number(json, "treatment", guard.Treatment);
                    json.WriteString("status", guard.Status);
                    json.WriteEndObject();
                }

                json.WriteEndArray();
                json.WriteEndObject();
            }
            else
            {
                json.WriteNull("comparison");
            }

            json.WriteEndObject();
        }

        return stream.ToArray();
    }

    private static void WriteBody(Utf8JsonWriter json, string name, ShiftCostBody body)
    {
        json.WriteStartObject(name);
        json.WriteNumber("shiftCount", body.ShiftCount);
        json.WriteNumber("shiftHours", body.ShiftHours);
        json.WriteNumber("straddlingHourRows", body.StraddlingHourRows);
        WriteBucket(json, "inShift", body.InShift);
        WriteBucket(json, "offShift", body.OffShift);
        WriteBucket(json, "unscheduled", body.Unscheduled);
        WriteBucket(json, "total", body.Total);
        WriteMeasure(json, "costPerShift", body.CostPerShift);
        WriteMeasure(json, "acceptedItems", body.AcceptedItems);
        WriteMeasure(json, "costPerAcceptedItem", body.CostPerAcceptedItem);
        json.WriteStartArray("agents");
        foreach (var agent in body.Agents)
        {
            json.WriteStartObject();
            json.WriteString("agentId", agent.AgentId);
            json.WriteBoolean("hasSchedule", agent.HasSchedule);
            json.WriteNumber("shiftCount", agent.ShiftCount);
            json.WriteNumber("shiftHours", agent.ShiftHours);
            WriteBucket(json, "inShift", agent.InShift);
            WriteBucket(json, "offShift", agent.OffShift);
            WriteBucket(json, "unscheduled", agent.Unscheduled);
            WriteMeasure(json, "costPerShift", agent.CostPerShift);
            json.WriteEndObject();
        }

        json.WriteEndArray();
        json.WriteEndObject();
    }

    private static void WriteBucket(Utf8JsonWriter json, string name, UsageBucket bucket)
    {
        json.WriteStartObject(name);
        json.WriteNumber("calls", bucket.Calls);
        json.WriteNumber("errorCalls", bucket.ErrorCalls);
        json.WriteNumber("estimatedCalls", bucket.EstimatedCalls);
        json.WriteNumber("unpricedCalls", bucket.UnpricedCalls);
        Number(json, "costUsd", bucket.CostUsd);
        Number(json, "cacheHitRatio", bucket.CacheHitRatio);
        json.WriteEndObject();
    }

    private static void WriteMeasure(Utf8JsonWriter json, string name, Measure measure)
    {
        json.WriteStartObject(name);
        Number(json, "value", measure.Value);
        if (measure.Reason is { } reason)
        {
            json.WriteString("unavailableReason", reason);
        }

        json.WriteBoolean("partial", measure.Partial);
        json.WriteEndObject();
    }

    private static void Number(Utf8JsonWriter json, string name, decimal? value)
    {
        if (value is { } v)
        {
            json.WriteNumber(name, v);
        }
        else
        {
            json.WriteNull(name);
        }
    }
}
