namespace Shifter.Api.Controllers;

/// <summary>
/// The calendar's own data — places, templates, days, payouts, expenses, documents, goals, events — is served by a
/// controller per resource, all under one tag in the API description, the one the clients' generated types have
/// always grouped it by.
/// </summary>
public static class BusinessApi
{
    public const string Tag = "Business";
}
