using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Features;
using TaskStatus = ProjectTracker.Api.Domain.TaskStatus;

namespace ProjectTracker.Api.Services;

/// <summary>Numbers that come in. 1e999 is valid JSON and becomes Infinity, which can be stored but never sent back: one of them would break every list it is in.</summary>
public static class Numbers
{
    /// <summary>Also a rule of the database for the order of tasks (AppDbContext).</summary>
    public const double Largest = 1e12;
    private const string TooBig = "A number is too big.";

    /// <summary>The place behind the last one.</summary>
    public static double After(double last) => Math.Clamp(last + 1, -Largest, Largest);

    public sealed class DoubleGuard : JsonConverter<double>
    {
        public override double Read(ref Utf8JsonReader r, Type type, JsonSerializerOptions o) =>
            (r.TokenType == JsonTokenType.String ? double.TryParse(r.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) : r.TokenType == JsonTokenType.Number & r.TryGetDouble(out v)) && Math.Abs(v) <= Largest ? v : throw new JsonException(TooBig);
        public override void Write(Utf8JsonWriter w, double v, JsonSerializerOptions o) => w.WriteNumberValue(v);
    }

    public sealed class DecimalGuard : JsonConverter<decimal>
    {
        public override decimal Read(ref Utf8JsonReader r, Type type, JsonSerializerOptions o) =>
            (r.TokenType == JsonTokenType.String ? decimal.TryParse(r.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) : r.TokenType == JsonTokenType.Number & r.TryGetDecimal(out v)) && Math.Abs(v) <= (decimal)Largest ? v : throw new JsonException(TooBig);
        public override void Write(Utf8JsonWriter w, decimal v, JsonSerializerOptions o) => w.WriteNumberValue(v);
    }
}

/// <summary>Words that come in and must be one of ours. TryParse alone also takes "42".</summary>
internal static class Choices
{
    private static bool Is<T>(string? s) where T : struct, Enum => s is null || Enum.TryParse<T>(s, out var v) && Enum.IsDefined(v);
    public static No? Wrong(string? status, string? priority) =>
        !Is<TaskStatus>(status) && !Guid.TryParse(status, out _) ? new(400, "That status isn't known.", Field: "status") : !Is<TaskPriority>(priority) ? new(400, "That priority isn't known.", Field: "priority") : null;
    public static No? Wrong(TaskRequest r) => Wrong(r.Status, r.Priority);
}
