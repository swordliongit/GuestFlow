using GuestFlow.Domain.Requests;
using GuestFlow.Infrastructure.Ai;
using GuestFlow.Infrastructure.Local;
using Microsoft.Extensions.Time.Testing;

namespace GuestFlow.Tests;

public class ClassifierTests
{
    [Fact]
    public void Valid_model_output_is_parsed()
    {
        var d = ClaudeClassifier.Parse("""{"department":"Technical","priority":"Urgent","summaryTr":"Klima çalışmıyor, oda çok sıcak."}""");
        Assert.Equal(Department.Technical, d.Department);
        Assert.Equal(Priority.Urgent, d.Priority);
        Assert.Equal("Klima çalışmıyor, oda çok sıcak.", d.SummaryTr);
    }

    [Theory]
    [InlineData("""{"department":"Spa","priority":"Normal","summaryTr":"x"}""")]          // unknown department
    [InlineData("""{"department":"technical","priority":"Normal","summaryTr":"x"}""")]    // wrong case
    [InlineData("""{"department":"Technical","priority":"Normal","summaryTr":"  "}""")]  // empty summary
    [InlineData("""{"department":"Technical","priority":"Normal"}""")]                   // missing field
    [InlineData("""{"department":"7","priority":"Normal","summaryTr":"x"}""")]           // numeric enum smuggling
    [InlineData("not json")]
    public void Off_schema_output_is_rejected_so_the_caller_falls_back(string json) =>
        Assert.ThrowsAny<Exception>(() => ClaudeClassifier.Parse(json));

    [Fact]
    public void Daily_budget_caps_calls_and_resets_next_utc_day()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 7, 1, 23, 0, 0, TimeSpan.Zero));
        var budget = new DailyBudget(new ClassifierOptions { DailyCallLimit = 2 }, clock);

        Assert.True(budget.TryTake());
        Assert.True(budget.TryTake());
        Assert.False(budget.TryTake());

        clock.Advance(TimeSpan.FromHours(1));
        Assert.True(budget.TryTake());
    }

    [Theory]
    [InlineData("Срочно! Не работает кондиционер", Department.Technical, Priority.Urgent)]
    [InlineData("Bitte zwei Handtücher", Department.Housekeeping, Priority.Normal)]
    [InlineData("Could we get a taxi at 9?", Department.FrontOffice, Priority.Normal)]
    [InlineData("Something else entirely", Department.FrontOffice, Priority.Normal)]
    public async Task Keyword_rules_cover_the_common_cases(string text, Department dept, Priority prio)
    {
        var d = await new KeywordClassifier().ClassifyAsync(text, "xx");
        Assert.Equal(dept, d.Department);
        Assert.Equal(prio, d.Priority);
    }
}
