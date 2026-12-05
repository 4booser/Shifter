namespace Shifter.Domain.Entities;

/// <summary>One time somebody was told that a venue needs a person tonight: who, and when. Counted per person, so however many listings go up in a city in one evening, nobody hears about more than a couple of them.</summary>
public sealed class GigUrgentAlert
{
    public int Id { get; set; }

    /// <summary>The account that was told.</summary>
    public int UserId { get; set; }
    public User? User { get; set; }

    public DateTime SentAt { get; set; }
}
