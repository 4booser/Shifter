using System.ComponentModel.DataAnnotations;

using Shifter.Application.Common.Text;

namespace Shifter.Api.Controllers;

/// <summary>How the page that asked writes money: the person's settings, which live in the browser.</summary>
// Every field is optional and an old page sends none of them, which reads as
// the default the page itself starts with: hryvnia, the mark in front, to the
// kopeck. A brief or a report that says a sum in a sentence then says it the
// way the figures drawn beside the sentence say it.
public sealed class MoneyQuery
{
    // «No mark» is a setting of its own and arrives as «mark=»; read as
    // missing, the way a query reads an empty value by default, it would put
    // the hryvnia back on every sum.
    [DisplayFormat(ConvertEmptyStringToNull = false)]
    public string? mark { get; init; }

    public bool? before { get; init; }

    public int? decimals { get; init; }

    public bool? group { get; init; }

    public string? @base { get; init; }

    public MoneyStyle ToStyle(string? lang) => MoneyStyle.Read(mark, before, decimals, group, @base, lang);
}
