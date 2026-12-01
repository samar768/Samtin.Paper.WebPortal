using System.Globalization;
using Techno.Paper.Api.Middleware;

namespace Techno.Paper.Api.Services;

public static class TransactionRules
{
    private static bool IsNumber(string type) =>
        type is "decimal" or "numeric" or "int" or "smallint" or "bigint" or "tinyint";

    internal static void Validate(IReadOnlyList<BuilderRule> rules,
        IReadOnlyDictionary<(string Section, string Column), (BuilderField Field, ColumnSpec Column)> fields)
    {
        var used = new HashSet<(string, string, string, string)>();
        foreach (var rule in rules)
        {
            if (rule is null || !fields.TryGetValue((rule.Section, rule.Field), out var target) || target.Field.Permission != "A" ||
                !used.Add((rule.Event, rule.Section, rule.Field, rule.Operator)))
                throw new ApiFault(422, "invalid_rule", "Rules must use eligible fields available to all authorized Sales users, without duplicates.");
            if (rule.Event == "LoadDefaults" && rule.Operator == "empty" && rule.Message is null && !string.IsNullOrWhiteSpace(rule.Value))
            {
                if (MetadataService.Validate(MetadataService.ExtensionField(target.Column, target.Field.Label), rule.Value) is null)
                    throw new ApiFault(422, "invalid_rule", "A default must have a typed value.");
                continue;
            }
            if (rule.Event == "BeforeSave" && !string.IsNullOrWhiteSpace(rule.Message) && rule.Message.Length <= 200 &&
                ((rule.Operator == "empty" && rule.Value is null) ||
                 (rule.Operator == "lessThanOrEqual" && IsNumber(target.Column.SqlType) &&
                  MetadataService.Validate(MetadataService.ExtensionField(target.Column, target.Field.Label), rule.Value) is not null)))
                continue;
            throw new ApiFault(422, "invalid_rule", "Use a typed default or a supported validation rule with a message.");
        }
    }

    internal static void ApplyDefaults(IReadOnlyList<BuilderRule> rules, string section, Dictionary<string, string?> values)
    {
        foreach (var rule in rules.Where(r => r.Event == "LoadDefaults" && r.Section == section))
            if (values.TryGetValue(rule.Field, out var current) && string.IsNullOrEmpty(current))
                values[rule.Field] = rule.Value;
    }

    internal static void CheckSave(IReadOnlyList<BuilderRule> rules, string section, IReadOnlyDictionary<string, object?> values, string path)
    {
        foreach (var rule in rules.Where(r => r.Event == "BeforeSave" && r.Section == section))
        {
            if (!values.TryGetValue(rule.Field, out var value))
                throw new ApiFault(409, "invalid_rule_binding", "A published rule target is not available. Request an administrator review.");
            var invalid = rule.Operator switch
            {
                "empty" => value is null || value is string text && string.IsNullOrWhiteSpace(text),
                "lessThanOrEqual" => value is not null &&
                    Convert.ToDecimal(value, CultureInfo.InvariantCulture) <= decimal.Parse(rule.Value!, CultureInfo.InvariantCulture),
                _ => throw new ApiFault(409, "invalid_rule_binding", "A published rule is unsupported. Request an administrator review.")
            };
            if (invalid) throw ApiFault.At(422, "field_rule", rule.Message!, $"{path}.{rule.Field}");
        }
    }
}
