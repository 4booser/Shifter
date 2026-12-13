namespace Shifter.Api.Controllers;

/// <summary>
/// The tags the API description groups routes under, for the areas served by more than one controller. A tag is what
/// the clients' generated types have always grouped an area by, and it stays the name the area had when it was one
/// controller: splitting a controller by resource changes neither a route nor a tag.
/// </summary>
public static class ApiTags
{
    /// <summary>The calendar's own data: places, templates, days, payouts, expenses, documents, goals, events.</summary>
    public const string Business = "Business";

    /// <summary>The freelance shift board.</summary>
    public const string Gigs = "Gigs";

    /// <summary>The manager's board of a team.</summary>
    public const string Planner = "Planner";

    /// <summary>Being in a team, its door, its members and its rota.</summary>
    public const string Teams = "Teams";

    /// <summary>Signing in and out, the second factor, a lost password, and the few settings that have always lived here.</summary>
    public const string Auth = "Auth";

    /// <summary>A roster written by one person and shared by link, from the writer's side.</summary>
    public const string Roster = "Roster";
}
