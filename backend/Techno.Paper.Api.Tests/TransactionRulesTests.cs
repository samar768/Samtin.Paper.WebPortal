using Techno.Paper.Api.Middleware;
using Techno.Paper.Api.Services;

namespace Techno.Paper.Api.Tests;

public sealed class TransactionRulesTests
{
    [Fact]
    public void DefaultsApplyOnlyToEmptyFieldsInTheRequestedSection()
    {
        BuilderRule[] rules =
        [
            new("LoadDefaults", "lines", "Measure", "empty", "1.000", null),
            new("LoadDefaults", "header", "Reference", "empty", "DEFAULT", null)
        ];
        var empty = new Dictionary<string, string?> { ["Measure"] = null, ["Reference"] = null };
        TransactionRules.ApplyDefaults(rules, "lines", empty);
        Assert.Equal("1.000", empty["Measure"]);
        Assert.Null(empty["Reference"]);

        empty["Measure"] = "0";
        TransactionRules.ApplyDefaults(rules, "lines", empty);
        Assert.Equal("0", empty["Measure"]);
    }

    [Fact]
    public void NumericValidationUsesExactThresholdAndReturnsTheSubmittedLinePath()
    {
        BuilderRule[] rules = [new("BeforeSave", "lines", "Measure", "lessThanOrEqual", "1.001", "Increase the measure.")];
        var line = new Dictionary<string, object?> { ["Measure"] = 1.002m };
        TransactionRules.CheckSave(rules, "lines", line, "lines[1]");

        line["Measure"] = 1.001m;
        var fault = Assert.Throws<ApiFault>(() => TransactionRules.CheckSave(rules, "lines", line, "lines[1]"));
        Assert.Equal(422, fault.Status);
        Assert.Equal("Increase the measure.", Assert.Single(fault.Errors!["lines[1].Measure"]));
    }

    [Theory]
    [InlineData("M", "1.000")]
    [InlineData("A", "1.0001")]
    public void PublicationRejectsRestrictedTargetsAndOutOfScaleDefaults(string permission, string value)
    {
        var fields = new Dictionary<(string, string), (BuilderField, ColumnSpec)>
        {
            [("lines", "Measure")] = (new("lines", "Measure", "Measure", permission),
                new("lines", "Measure", "decimal", 9, 12, 3, true, false, null))
        };
        BuilderRule[] rules = [new("LoadDefaults", "lines", "Measure", "empty", value, null)];
        Assert.Equal(422, Assert.Throws<ApiFault>(() => TransactionRules.Validate(rules, fields)).Status);
    }
}
