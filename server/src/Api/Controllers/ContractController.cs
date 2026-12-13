using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using Shifter.Domain.Entities;

namespace Shifter.Api.Controllers;

/// <summary>What to ask before signing.</summary>
[Authorize]
[Route("shifter/v1/contract")]
public class ContractController : ControllerBase
{
    /// <summary>Longer than any contract anybody pastes into a phone.</summary>
    private const int MaxLength = 200_000;

    /// <summary>That many characters on the wire: two bytes each for Cyrillic, and room for what JSON adds around line breaks and quotes. The clients cut the text to fit before sending, so this is met only by something that is not one of them.</summary>
    private const int MaxBytes = 450_000;

    [HttpPost("questions")]
    [RequestSizeLimit(MaxBytes)]
    public ActionResult<ContractQuestionsDto> Questions([FromBody] ContractDto request)
    {
        var text = request.text ?? string.Empty;

        if (text.Length > MaxLength) text = text[..MaxLength];

        var missing = ContractQuestions.Missing(text);
        var read = text.Trim().Length >= ContractQuestions.MinimumLength;

        return Ok(new ContractQuestionsDto(
            read,
            missing,
            read
                ? ContractQuestions.AlwaysWorthAsking.Where(topic => !missing.Contains(topic)).ToArray()
                : []));
    }
}

public record ContractDto(string? text);

/// <summary>What a pasted contract leaves unsaid, and what is worth asking about before signing it anyway.</summary>
public record ContractQuestionsDto(
    /// <summary>Whether there was enough text to read at all, said separately from "nothing is missing": a fragment and a complete contract both produce an empty list and they are not the same answer.</summary>
    bool read,
    IReadOnlyList<string> missing,
    /// <summary>Raised whatever the contract says about them: these are the two usually written in a way that is true and incomplete. Empty where there was nothing to read. A fragment produced two questions about a document nobody submitted, and a client that forgot to check <c>read</c> would have shown them.</summary>
    string[] also);
