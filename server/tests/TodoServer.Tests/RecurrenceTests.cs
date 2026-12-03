using System.Text.Json.Nodes;
using TodoServer.Sync;

namespace TodoServer.Tests;

public sealed class RecurrenceTests
{
    private static string Next(string recurrenceJson, string due) =>
        Recurrence.Format(Recurrence.Next(JsonNode.Parse(recurrenceJson)!.AsObject(), Recurrence.ParseDate(due)));

    [Theory]
    // the captured case: weekly on Sunday, completed on Sunday 2026-11-29
    [InlineData("""{"FirstDayOfWeek":"Sunday","Interval":1,"RecurrenceType":"Weekly","WeekDays":["Sunday"]}""", "2026-11-29", "2026-12-06")]
    [InlineData("""{"Interval":1,"RecurrenceType":"Weekly","WeekDays":["Monday","Wednesday"]}""", "2026-11-30", "2026-12-02")]
    [InlineData("""{"Interval":1,"RecurrenceType":"Weekly","WeekDays":["Monday","Wednesday"]}""", "2026-12-02", "2026-12-07")]
    // every 2 weeks on Mon+Wed: Wed same week, then Mon two weeks later
    [InlineData("""{"FirstDayOfWeek":"Monday","Interval":2,"RecurrenceType":"Weekly","WeekDays":["Monday","Wednesday"]}""", "2026-11-30", "2026-12-02")]
    [InlineData("""{"FirstDayOfWeek":"Monday","Interval":2,"RecurrenceType":"Weekly","WeekDays":["Monday","Wednesday"]}""", "2026-12-02", "2026-12-14")]
    [InlineData("""{"Interval":1,"RecurrenceType":"Weekly","WeekDays":[]}""", "2026-12-01", "2026-12-08")]
    [InlineData("""{"Interval":1,"RecurrenceType":"WeekDays","WeekDays":[]}""", "2026-12-04", "2026-12-07")]
    [InlineData("""{"Interval":1,"RecurrenceType":"WeekDays"}""", "2026-12-01", "2026-12-02")]
    [InlineData("""{"Interval":1,"RecurrenceType":"Daily"}""", "2026-12-31", "2027-01-01")]
    [InlineData("""{"Interval":3,"RecurrenceType":"Daily"}""", "2026-12-30", "2027-01-02")]
    [InlineData("""{"Interval":1,"RecurrenceType":"Monthly"}""", "2027-01-31", "2027-02-28")]
    [InlineData("""{"Interval":2,"RecurrenceType":"Monthly"}""", "2026-11-15", "2027-01-15")]
    [InlineData("""{"Interval":1,"RecurrenceType":"Yearly"}""", "2028-02-29", "2029-02-28")]
    [InlineData("""{"Interval":3,"RecurrenceType":"Custom","IntervalType":"Days"}""", "2026-12-01", "2026-12-04")]
    [InlineData("""{"Interval":2,"RecurrenceType":"Custom","IntervalType":"Weeks","WeekDays":["Friday"],"FirstDayOfWeek":"Monday"}""", "2026-12-04", "2026-12-18")]
    [InlineData("""{"Interval":6,"RecurrenceType":"Custom","IntervalType":"Months"}""", "2026-12-01", "2027-06-01")]
    [InlineData("""{"Interval":0,"RecurrenceType":"Yearly"}""", "2026-12-01", "2027-12-01")]
    // captured 2026-12-03 (Thursday): the app's exact objects and Microsoft's next due dates
    [InlineData("""{"FirstDayOfWeek":"Sunday","Interval":1,"IntervalType":null,"RecurrenceType":"Daily","WeekDays":[]}""", "2026-12-03", "2026-12-04")]
    [InlineData("""{"FirstDayOfWeek":"Sunday","Interval":1,"IntervalType":null,"RecurrenceType":"WeekDays","WeekDays":[]}""", "2026-12-03", "2026-12-04")]
    [InlineData("""{"FirstDayOfWeek":"Sunday","Interval":1,"IntervalType":null,"RecurrenceType":"Weekly","WeekDays":["Thursday"]}""", "2026-12-03", "2026-12-10")]
    [InlineData("""{"FirstDayOfWeek":"Sunday","Interval":1,"IntervalType":null,"RecurrenceType":"Monthly","WeekDays":[]}""", "2026-12-03", "2027-01-03")]
    [InlineData("""{"FirstDayOfWeek":"Sunday","Interval":1,"IntervalType":null,"RecurrenceType":"Yearly","WeekDays":[]}""", "2026-12-03", "2027-12-03")]
    [InlineData("""{"FirstDayOfWeek":"Sunday","Interval":2,"IntervalType":"Weeks","RecurrenceType":"Custom","WeekDays":["Monday","Thursday"]}""", "2026-12-03", "2026-12-14")]
    public void Next_due_date(string recurrence, string due, string expected) =>
        Assert.Equal(expected, Next(recurrence, due));
}
