using Microsoft.EntityFrameworkCore;
using Shifter.Domain.Entities;

namespace Shifter.Infrastructure.Persistence.DbContexts;

public class ShifterDbContext : DbContext
{
    public ShifterDbContext(DbContextOptions<ShifterDbContext> options)
        : base(options) { }

    public DbSet<User> Users => Set<User>();
    public DbSet<Day> Days => Set<Day>();
    public DbSet<Shift> Shifts => Set<Shift>();
    public DbSet<Sales> Sales => Set<Sales>();
    public DbSet<DaySale> DaySales => Set<DaySale>();
    public DbSet<DayShift> DayShifts => Set<DayShift>();
    public DbSet<Payout> Payouts => Set<Payout>();
    public DbSet<Location> Locations => Set<Location>();
    public DbSet<Team> Teams => Set<Team>();
    public DbSet<TeamMember> TeamMembers => Set<TeamMember>();
    public DbSet<TeamJoinRequest> TeamJoinRequests => Set<TeamJoinRequest>();
    public DbSet<TeamFormerMember> TeamFormerMembers => Set<TeamFormerMember>();
    public DbSet<Event> Events => Set<Event>();
    public DbSet<EventTemplate> EventTemplates => Set<EventTemplate>();
    public DbSet<ExpenseRule> ExpenseRules => Set<ExpenseRule>();
    public DbSet<ScreenOpen> ScreenOpens => Set<ScreenOpen>();
    public DbSet<DayWeather> DayWeather => Set<DayWeather>();
    public DbSet<TaxProfile> TaxProfiles => Set<TaxProfile>();
    public DbSet<CoverOffer> CoverOffers => Set<CoverOffer>();
    public DbSet<Goal> Goals => Set<Goal>();
    public DbSet<GoalCheer> GoalCheers => Set<GoalCheer>();
    public DbSet<WebhookEndpoint> WebhookEndpoints => Set<WebhookEndpoint>();
    public DbSet<WebhookDelivery> WebhookDeliveries => Set<WebhookDelivery>();
    public DbSet<PushSubscription> PushSubscriptions => Set<PushSubscription>();
    public DbSet<PlannedAssignment> PlannedAssignments => Set<PlannedAssignment>();
    public DbSet<DayAudit> DayAudits => Set<DayAudit>();
    public DbSet<TelegramLink> TelegramLinks => Set<TelegramLink>();
    public DbSet<GigListing> GigListings => Set<GigListing>();
    public DbSet<GigResponse> GigResponses => Set<GigResponse>();
    public DbSet<GigPhoto> GigPhotos => Set<GigPhoto>();
    public DbSet<GigSeeker> GigSeekers => Set<GigSeeker>();
    public DbSet<GigContactView> GigContactViews => Set<GigContactView>();
    public DbSet<GigReview> GigReviews => Set<GigReview>();
    public DbSet<GigReport> GigReports => Set<GigReport>();
    public DbSet<GigBlock> GigBlocks => Set<GigBlock>();
    public DbSet<GigUrgentAlert> GigUrgentAlerts => Set<GigUrgentAlert>();
    public DbSet<PasswordReset> PasswordResets => Set<PasswordReset>();
    public DbSet<ShiftSwap> ShiftSwaps => Set<ShiftSwap>();
    public DbSet<DailyBrief> DailyBriefs => Set<DailyBrief>();
    public DbSet<AssistantMessage> AssistantMessages => Set<AssistantMessage>();
    public DbSet<PeriodSettlement> PeriodSettlements => Set<PeriodSettlement>();
    public DbSet<ExchangeRate> ExchangeRates => Set<ExchangeRate>();
    public DbSet<Availability> Availabilities => Set<Availability>();
    public DbSet<DeviceToken> DeviceTokens => Set<DeviceToken>();
    public DbSet<LeaveRequest> LeaveRequests => Set<LeaveRequest>();
    public DbSet<WorkExpense> Expenses => Set<WorkExpense>();
    public DbSet<WorkDocument> Documents => Set<WorkDocument>();
    public DbSet<Handover> Handovers => Set<Handover>();
    public DbSet<StopItem> StopItems => Set<StopItem>();
    public DbSet<TeamPool> TeamPools => Set<TeamPool>();
    public DbSet<Roster> Rosters => Set<Roster>();
    public DbSet<RosterPerson> RosterPeople => Set<RosterPerson>();
    public DbSet<RosterPosition> RosterPositions => Set<RosterPosition>();
    public DbSet<RosterShift> RosterShifts => Set<RosterShift>();
    public DbSet<RosterPersonPosition> RosterPersonPositions => Set<RosterPersonPosition>();
    public DbSet<JwtToken> Tokens => Set<JwtToken>();
    public DbSet<TelegramLinkCode> TelegramLinkCodes => Set<TelegramLinkCode>();
    public DbSet<TelegramPosition> TelegramPositions => Set<TelegramPosition>();
    public DbSet<SignInTicket> SignInTickets => Set<SignInTicket>();
    public DbSet<PhotoReading> PhotoReadings => Set<PhotoReading>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ShifterDbContext).Assembly);

        // One account per chat, one chat per account row.
        modelBuilder.Entity<TelegramLink>()
            .HasIndex(link => link.ChatId)
            .IsUnique();

        modelBuilder.Entity<TelegramLink>()
            .HasIndex(link => link.UserId)
            .IsUnique();

        // The columns that name a person by id and used to have no key behind
        // them. The account delete clears them by hand and still does; the
        // keys are there for whatever removes a person some other way, which
        // the demonstration sweep once did, leaving chats, reviews and swaps
        // naming nobody. A chat, a review and a swap go with the person.
        modelBuilder.Entity<TelegramLink>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(link => link.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<GigReview>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(review => review.AuthorUserId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<GigReview>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(review => review.TargetUserId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ShiftSwap>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(swap => swap.ProposerUserId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ShiftSwap>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(swap => swap.TargetUserId)
            .OnDelete(DeleteBehavior.Cascade);

        /* What happens to a child row when its parent goes is a rule, not a detail — and it belongs here, once, for… */
        modelBuilder.Entity<Break>()
            .HasOne(rest => rest.Shift)
            .WithMany(shift => shift.Breaks)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ExpenseRule>()
            .HasOne(rule => rule.Location)
            .WithMany()
            .HasForeignKey(rule => rule.LocationId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<Payout>()
            .HasOne(payout => payout.Location)
            .WithMany()
            .HasForeignKey(payout => payout.LocationId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<Shift>()
            .HasOne(shift => shift.Location)
            .WithMany()
            .HasForeignKey(shift => shift.LocationId)
            .OnDelete(DeleteBehavior.SetNull);

        // Held on the template's own row, so it arrives with every read of it:
        // templates are loaded in too many places for an Include to be
        // remembered at each, and a forgotten one would just mean wrong hours.
        modelBuilder.Entity<Shift>()
            .OwnsMany(shift => shift.WeekHours, hours => hours.ToJson());

        // On for the templates already there too. The sentinel is what lets a
        // false through: EF leaves a value matching it to the column's default,
        // and left at the type's own zero that would be the false being dropped.
        modelBuilder.Entity<Shift>()
            .Property(shift => shift.AutoClock)
            .HasDefaultValue(true)
            .HasSentinel(true);

        // The close job asks every minute which days fall near today, for
        // everybody, which no index keyed by user can answer.
        modelBuilder.Entity<Day>()
            .HasIndex(day => day.Date);

        // A listing belongs to whoever posted it, so it leaves with them.
        // Without this the foreign key is left at NO ACTION and anybody who
        // has ever posted a gig simply cannot delete their account.
        modelBuilder.Entity<GigListing>()
            .HasOne(gig => gig.Owner)
            .WithMany()
            .HasForeignKey(gig => gig.OwnerUserId)
            .OnDelete(DeleteBehavior.Cascade);

        // The board reads open gigs by date; owners read their own.
        modelBuilder.Entity<GigListing>()
            .HasIndex(gig => new { gig.Status, gig.Date });
        modelBuilder.Entity<GigListing>()
            .HasIndex(gig => gig.OwnerUserId);

        // A listing's photographs go with it, and are read by their address
        // or as one listing's set in order.
        modelBuilder.Entity<GigPhoto>()
            .HasOne(photo => photo.Listing).WithMany()
            .HasForeignKey(photo => photo.ListingId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<GigPhoto>()
            .HasIndex(photo => photo.Key)
            .IsUnique();
        modelBuilder.Entity<GigPhoto>()
            .HasIndex(photo => new { photo.ListingId, photo.Position });
        modelBuilder.Entity<GigPhoto>()
            .Property(photo => photo.Key)
            .HasMaxLength(GigPhoto.KeyLength);

        // One card per person; employers browse the active ones.
        modelBuilder.Entity<GigSeeker>()
            .HasIndex(seeker => seeker.UserId)
            .IsUnique();
        modelBuilder.Entity<GigSeeker>()
            .HasIndex(seeker => seeker.IsActive);

        // A record of a card's contacts being shown belongs to both people
        // in it and outlives neither: it goes with the card, and it goes
        // with whoever looked. Left at the default, the second of these
        // would be what stops an account that ever looked at a contact from
        // being deleted.
        modelBuilder.Entity<GigContactView>()
            .HasOne(view => view.Seeker).WithMany()
            .HasForeignKey(view => view.SeekerId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<GigContactView>()
            .HasOne(view => view.Viewer).WithMany()
            .HasForeignKey(view => view.ViewerUserId)
            .OnDelete(DeleteBehavior.Cascade);

        // Read as "who has been shown this card's contacts, latest first".
        modelBuilder.Entity<GigContactView>()
            .HasIndex(view => new { view.SeekerId, view.ViewedAt });

        // A complaint names two people, the one who made it and the one it is
        // about, and goes with either of them.
        modelBuilder.Entity<GigReport>()
            .HasOne(report => report.Reporter).WithMany()
            .HasForeignKey(report => report.ReporterUserId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<GigReport>()
            .HasOne(report => report.TargetUser).WithMany()
            .HasForeignKey(report => report.TargetUserId)
            .OnDelete(DeleteBehavior.Cascade);

        // One complaint per person per thing: a second is answered with 409
        // rather than counted again towards hiding it.
        modelBuilder.Entity<GigReport>()
            .HasIndex(report => new { report.ReporterUserId, report.Kind, report.TargetId })
            .IsUnique();
        modelBuilder.Entity<GigReport>()
            .HasIndex(report => new { report.Kind, report.TargetId });
        modelBuilder.Entity<GigReport>()
            .HasIndex(report => report.TargetUserId);
        modelBuilder.Entity<GigReport>()
            .Property(report => report.Text)
            .HasMaxLength(GigReport.TextMax);

        // The same for a block: it belongs to both people in it.
        modelBuilder.Entity<GigBlock>()
            .HasOne(block => block.User).WithMany()
            .HasForeignKey(block => block.UserId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<GigBlock>()
            .HasOne(block => block.Blocked).WithMany()
            .HasForeignKey(block => block.BlockedUserId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<GigBlock>()
            .HasIndex(block => new { block.UserId, block.BlockedUserId, block.Kind })
            .IsUnique();
        modelBuilder.Entity<GigBlock>()
            .HasIndex(block => block.BlockedUserId);
        modelBuilder.Entity<GigBlock>()
            .Property(block => block.Label)
            .HasMaxLength(GigBlock.LabelMax);

        // Read as "how many has this person been told about lately", and gone
        // with the person.
        modelBuilder.Entity<GigUrgentAlert>()
            .HasOne(alert => alert.User).WithMany()
            .HasForeignKey(alert => alert.UserId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<GigUrgentAlert>()
            .HasIndex(alert => new { alert.UserId, alert.SentAt });

        // One row per token, however many phones a person signs in on.
        modelBuilder.Entity<DeviceToken>()
            .HasIndex(device => device.Token)
            .IsUnique();
        modelBuilder.Entity<DeviceToken>()
            .HasIndex(device => device.UserId);

        // One block per person per day per team; the board reads a range.
        modelBuilder.Entity<Availability>()
            .HasIndex(block => new { block.TeamId, block.UserId, block.Date })
            .IsUnique();
        modelBuilder.Entity<Availability>()
            .HasIndex(block => new { block.TeamId, block.Date });

        // ==== Everything a person owns goes when they do ====
        //
        // These columns named a user by id with no navigation, so EF made no
        // foreign key at all and account deletion left them behind: an entire
        // calendar — dates, hours, wages, tips, fines, notes — living forever
        // under an id that no longer exists. The navigations above are what
        // make the keys real; the behaviour is written here so the intent is
        // in one place.
        // Pointed at the collection User already has. WithMany() with no
        // argument would leave that collection unclaimed, and EF would build a
        // second relationship for it on a shadow column — two foreign keys to
        // the same place, one of which no query knows about.
        modelBuilder.Entity<Day>()
            .HasOne(day => day.User).WithMany(user => user.CalendarDays)
            .HasForeignKey(day => day.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<DayAudit>()
            .HasOne(entry => entry.User).WithMany()
            .HasForeignKey(entry => entry.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<Availability>()
            .HasOne(block => block.User).WithMany()
            .HasForeignKey(block => block.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<LeaveRequest>()
            .HasOne(request => request.User).WithMany()
            .HasForeignKey(request => request.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<PlannedAssignment>()
            .HasOne(entry => entry.User).WithMany()
            .HasForeignKey(entry => entry.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<CoverOffer>()
            .HasOne(offer => offer.Owner).WithMany()
            .HasForeignKey(offer => offer.OwnerUserId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<CoverOffer>()
            .HasOne(offer => offer.Claimant).WithMany()
            .HasForeignKey(offer => offer.ClaimantUserId)
            .OnDelete(DeleteBehavior.Cascade);

        // The second person on a row is forgotten rather than cascaded: a
        // manager leaving must not take everybody's approved holidays or the
        // rota they built with them. The decision stands; the name goes.
        modelBuilder.Entity<LeaveRequest>()
            .HasOne(request => request.DecidedBy).WithMany()
            .HasForeignKey(request => request.DecidedByUserId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<PlannedAssignment>()
            .HasOne(entry => entry.CreatedBy).WithMany()
            .HasForeignKey(entry => entry.CreatedByUserId)
            .OnDelete(DeleteBehavior.SetNull);

        // One pool per crew per night. The unique key is the whole point: the
        // reason five people had five numbers is that nothing stopped them.
        modelBuilder.Entity<TeamPool>()
            .HasIndex(pool => new { pool.TeamId, pool.Date })
            .IsUnique();

        modelBuilder.Entity<TeamPool>()
            .HasOne(pool => pool.EnteredBy).WithMany()
            .HasForeignKey(pool => pool.EnteredByUserId)
            .OnDelete(DeleteBehavior.SetNull);

        // The name on a note is forgotten when somebody leaves; the note is
        // not. Losing what the crew was told because its author closed their
        // account would be the wrong way round.
        modelBuilder.Entity<Handover>()
            .HasOne(note => note.UpdatedBy).WithMany()
            .HasForeignKey(note => note.UpdatedByUserId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<StopItem>()
            .HasOne(item => item.RaisedBy).WithMany()
            .HasForeignKey(item => item.RaisedByUserId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<StopItem>()
            .HasOne(item => item.ClearedBy).WithMany()
            .HasForeignKey(item => item.ClearedByUserId)
            .OnDelete(DeleteBehavior.SetNull);

        // One handover per crew per day: it is the thing you read once, not a
        // thread. The unique key says so rather than the service.
        modelBuilder.Entity<Handover>()
            .HasIndex(note => new { note.TeamId, note.Date })
            .IsUnique();

        // Read as "what is the room missing right now", so the open ones have
        // to come off an index rather than a scan of everything ever raised.
        modelBuilder.Entity<StopItem>()
            .HasIndex(item => new { item.TeamId, item.ClearedAt });

        // Always read as "what of mine runs out soonest".
        modelBuilder.Entity<WorkDocument>()
            .HasIndex(document => new { document.UserId, document.ExpiresOn });

        modelBuilder.Entity<WorkDocument>()
            .HasOne(document => document.User).WithMany()
            .HasForeignKey(document => document.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        // The share link is looked up by slug and must be one listing only.
        modelBuilder.Entity<GigListing>()
            .HasIndex(listing => listing.ShareSlug)
            .IsUnique();

        // A roster is the owner's, and everything under it goes with it: the
        // names on it have no account of their own to outlive it in.
        modelBuilder.Entity<Roster>()
            .HasOne(roster => roster.User).WithMany()
            .HasForeignKey(roster => roster.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<Roster>()
            .Property(roster => roster.Title).HasMaxLength(Roster.TitleMax);
        modelBuilder.Entity<Roster>()
            .Property(roster => roster.ShareSlug).HasMaxLength(Roster.SlugLength);

        // The link is looked up by slug and must open one roster only. Filtered
        // because most rosters are never shared.
        modelBuilder.Entity<Roster>()
            .HasIndex(roster => roster.ShareSlug)
            .IsUnique()
            .HasFilter("\"ShareSlug\" IS NOT NULL");

        modelBuilder.Entity<RosterPerson>()
            .HasOne(person => person.Roster).WithMany(roster => roster.People)
            .HasForeignKey(person => person.RosterId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<RosterPerson>()
            .Property(person => person.Name).HasMaxLength(RosterPerson.NameMax);
        modelBuilder.Entity<RosterPerson>()
            .Property(person => person.Position).HasMaxLength(RosterPerson.PositionMax);
        modelBuilder.Entity<RosterPerson>()
            .Property(person => person.Colour).HasMaxLength(7);

        // On the roster's own row, like a template's weekdays: every read of a
        // roster that needs them already reads the roster.
        modelBuilder.Entity<Roster>()
            .OwnsMany(roster => roster.VenueHours, hours => hours.ToJson());

        modelBuilder.Entity<RosterPosition>()
            .HasOne(position => position.Roster).WithMany(roster => roster.Positions)
            .HasForeignKey(position => position.RosterId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<RosterPosition>()
            .Property(position => position.Name).HasMaxLength(RosterPosition.NameMax);
        modelBuilder.Entity<RosterPosition>()
            .OwnsMany(position => position.WeekHours, hours => hours.ToJson());

        // Exact, so only a backstop: "Бар" and "бар" are one position, and the
        // service decides that under the roster's defaults lock.
        modelBuilder.Entity<RosterPosition>()
            .HasIndex(position => new { position.RosterId, position.Name })
            .IsUnique();
        modelBuilder.Entity<RosterPosition>()
            .ToTable(table => table.HasCheckConstraint(
                "CK_RosterPositions_Hours",
                "(\"StartTime\" IS NULL) = (\"EndTime\" IS NULL) AND (\"HoursMode\" = 1) = (\"StartTime\" IS NOT NULL)"));

        // A person outlives their position: deleting "Кухня" leaves the cooks on the roster.
        modelBuilder.Entity<RosterPerson>()
            .HasOne(person => person.RosterPosition).WithMany()
            .HasForeignKey(person => person.RosterPositionId)
            .OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<RosterPerson>()
            .OwnsMany(person => person.WeekHours, hours => hours.ToJson());

        // A person's other positions. Either side going takes the row along:
        // the person keeps their main one and whatever else is left.
        modelBuilder.Entity<RosterPersonPosition>()
            .HasKey(row => new { row.RosterPersonId, row.RosterPositionId });
        modelBuilder.Entity<RosterPersonPosition>()
            .HasOne(row => row.Person).WithMany(person => person.MorePositions)
            .HasForeignKey(row => row.RosterPersonId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<RosterPersonPosition>()
            .HasOne(row => row.Position).WithMany()
            .HasForeignKey(row => row.RosterPositionId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<RosterPerson>()
            .ToTable(table =>
            {
                table.HasCheckConstraint(
                    "CK_RosterPeople_Hours",
                    "(\"StartTime\" IS NULL) = (\"EndTime\" IS NULL)");
                table.HasCheckConstraint(
                    "CK_RosterPeople_Pattern",
                    "(\"CycleOn\" IS NULL) = (\"CycleOff\" IS NULL) AND (\"CycleOn\" IS NULL) = (\"CycleFrom\" IS NULL) AND (\"PatternWeekdays\" IS NULL OR \"CycleOn\" IS NULL)");
            });

        // Hours both or neither: neither is a day worked at no set time.
        modelBuilder.Entity<RosterShift>()
            .ToTable(table => table.HasCheckConstraint(
                "CK_RosterShifts_Hours",
                "(\"StartTime\" IS NULL) = (\"EndTime\" IS NULL)"));

        modelBuilder.Entity<RosterShift>()
            .HasOne(shift => shift.Roster).WithMany()
            .HasForeignKey(shift => shift.RosterId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<RosterShift>()
            .HasOne(shift => shift.Person).WithMany()
            .HasForeignKey(shift => shift.RosterPersonId)
            .OnDelete(DeleteBehavior.Cascade);

        // A day worked at a position since deleted is worked at the person's main one.
        modelBuilder.Entity<RosterShift>()
            .HasOne(shift => shift.Position).WithMany()
            .HasForeignKey(shift => shift.RosterPositionId)
            .OnDelete(DeleteBehavior.SetNull);

        // One shift per person per day. The cell save upserts on this pair, so
        // the key is what keeps two devices from stacking a second one.
        modelBuilder.Entity<RosterShift>()
            .HasIndex(shift => new { shift.RosterPersonId, shift.Date })
            .IsUnique();

        // Always read as one roster's month.
        modelBuilder.Entity<RosterShift>()
            .HasIndex(shift => new { shift.RosterId, shift.Date });

        // Read two ways: everything a crew has pending, and one person's own
        // history. No unique key — a person can ask for July and September.
        modelBuilder.Entity<LeaveRequest>()
            .HasIndex(request => new { request.TeamId, request.From });
        modelBuilder.Entity<LeaveRequest>()
            .HasIndex(request => new { request.TeamId, request.UserId });

        // Always read as a range for one person, exactly like payouts.
        modelBuilder.Entity<WorkExpense>()
            .HasIndex(expense => new { expense.UserId, expense.Date });

        // An expense outlives the place that caused it — a taxi home is still
        // money spent after the bar closes for good — so deleting a place
        // detaches rather than deletes.
        modelBuilder.Entity<WorkExpense>()
            .HasOne(expense => expense.Location)
            .WithMany()
            .HasForeignKey(expense => expense.LocationId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<WorkExpense>()
            .HasOne(expense => expense.User)
            .WithMany()
            .HasForeignKey(expense => expense.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        // One line under one period: closing the same shortfall twice is not
        // a second event, and the unique key says so rather than the service.
        modelBuilder.Entity<PeriodSettlement>()
            .HasIndex(entry => new { entry.UserId, entry.LocationId, entry.PeriodFrom, entry.Stream })
            .IsUnique();

        // One rate per currency per day, and that is the only way it is read.
        modelBuilder.Entity<ExchangeRate>()
            .HasIndex(rate => new { rate.Code, rate.Date })
            .IsUnique();

        // The thread is always read newest-first for one person.
        modelBuilder.Entity<AssistantMessage>()
            .HasIndex(message => new { message.UserId, message.CreatedAt });

        // One brief per person per day in each language: the page and the
        // phone may read the same day in two, and each keeps its own words
        // rather than writing over the other's.
        modelBuilder.Entity<DailyBrief>()
            .HasIndex(brief => new { brief.UserId, brief.Date, brief.Language })
            .IsUnique();

        // Both sides read their own pending swaps.
        modelBuilder.Entity<ShiftSwap>()
            .HasIndex(swap => new { swap.TeamId, swap.Status });
        modelBuilder.Entity<ShiftSwap>()
            .HasIndex(swap => swap.TargetUserId);
        modelBuilder.Entity<ShiftSwap>()
            .HasIndex(swap => swap.ProposerUserId);

        // A reset is looked up by its hash, and an address by itself.
        modelBuilder.Entity<PasswordReset>()
            .HasIndex(reset => reset.TokenHash)
            .IsUnique();
        modelBuilder.Entity<User>()
            .HasIndex(user => user.Email);
        modelBuilder.Entity<User>()
            .HasIndex(user => user.ReferralCode)
            .IsUnique();

        // One verdict per author per target per listing; reputations are read by target.
        modelBuilder.Entity<GigReview>()
            .HasIndex(review => new { review.ListingId, review.AuthorUserId, review.TargetUserId })
            .IsUnique();
        modelBuilder.Entity<GigReview>()
            .HasIndex(review => review.TargetUserId);

        modelBuilder.Entity<ExpenseRule>()
            .HasIndex(rule => rule.UserId);

        // One arrangement per person per year, because rates change by year
        // and a profile that spanned two of them would be right for neither.
        modelBuilder.Entity<TaxProfile>()
            .HasIndex(profile => new { profile.UserId, profile.Year })
            .IsUnique();

        // Weather is written once per place per day and never rewritten: the
        // fourteenth of March had the weather it had. The unique index is the
        // thing that makes a second fetch harmless rather than a duplicate.
        modelBuilder.Entity<DayWeather>()
            .HasIndex(row => new { row.LocationId, row.Date })
            .IsUnique();

        // One row per screen per day, which is what makes the increment an
        // increment rather than a growing table of events. An events table is
        // how a counter quietly becomes a log of who did what and when.
        modelBuilder.Entity<ScreenOpen>()
            .HasIndex(row => new { row.Day, row.Screen })
            .IsUnique();

        // Stopping a standing cost must not remove the months of it that were
        // already paid, so the expenses it produced merely lose the link.
        modelBuilder.Entity<WorkExpense>()
            .HasOne(expense => expense.Rule)
            .WithMany()
            .HasForeignKey(expense => expense.RuleId)
            .OnDelete(DeleteBehavior.SetNull);

        // The palette is read whole, per person, on every calendar load.
        modelBuilder.Entity<EventTemplate>()
            .HasIndex(item => item.UserId);

        // Losing a palette entry must not take the days with it: the events
        // keep their own copy of everything and simply stop pointing at it.
        modelBuilder.Entity<Event>()
            .HasOne(item => item.Template)
            .WithMany()
            .HasForeignKey(item => item.TemplateId)
            .OnDelete(DeleteBehavior.SetNull);

        // Stage and the two Shared* properties are worked out from the
        // timestamps beside them; a column for either would be a second copy
        // of the same truth, free to drift out of step with the first.
        modelBuilder.Entity<GigResponse>().Ignore(reply => reply.Stage);
        modelBuilder.Entity<GigResponse>().Ignore(reply => reply.SharedPhone);
        modelBuilder.Entity<GigResponse>().Ignore(reply => reply.SharedTelegram);

        // One person answers one listing once.
        modelBuilder.Entity<GigResponse>()
            .HasIndex(reply => new { reply.ListingId, reply.UserId })
            .IsUnique();
        modelBuilder.Entity<GigResponse>()
            .HasIndex(reply => reply.UserId);
        modelBuilder.Entity<GigResponse>()
            .HasOne(reply => reply.Listing)
            .WithMany(gig => gig.Responses)
            .HasForeignKey(reply => reply.ListingId)
            .OnDelete(DeleteBehavior.Cascade);

        // A day's history is read as one day's list, newest first.
        modelBuilder.Entity<DayAudit>()
            .HasIndex(audit => new { audit.UserId, audit.Date });

        // The board is read week by week, always inside one team.
        modelBuilder.Entity<PlannedAssignment>()
            .HasIndex(assignment => new { assignment.TeamId, assignment.Date });

        // "What is waiting for me" is the other frequent question.
        modelBuilder.Entity<PlannedAssignment>()
            .HasIndex(assignment => new { assignment.UserId, assignment.Status });

        modelBuilder.Entity<PlannedAssignment>()
            .HasOne(assignment => assignment.Team)
            .WithMany()
            .HasForeignKey(assignment => assignment.TeamId)
            .OnDelete(DeleteBehavior.Cascade);

        // A browser re-subscribing must land on its old row, not add a twin
        // that doubles every notification.
        modelBuilder.Entity<PushSubscription>()
            .HasIndex(subscription => subscription.Endpoint)
            .IsUnique();

        // A deleted account takes its devices with it.
        modelBuilder.Entity<PushSubscription>()
            .HasOne(subscription => subscription.User)
            .WithMany()
            .HasForeignKey(subscription => subscription.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        // The registration check and the insert are separate operations, so
        // without this two simultaneous sign-ups could both claim one login.
        modelBuilder.Entity<User>()
            .HasIndex(user => user.Login)
            .IsUnique();

        // One Shifter account per Google account. Filtered so the many users
        // without one do not all collide on NULL.
        modelBuilder.Entity<User>()
            .HasIndex(user => user.GoogleSubject)
            .IsUnique()
            .HasFilter("\"GoogleSubject\" IS NOT NULL");

        // A user has at most one row per date. The day endpoint upserts on this
        // pair, so a duplicate would silently split one day into two.
        modelBuilder.Entity<Day>()
            .HasIndex(day => new { day.UserId, day.Date })
            .IsUnique();

        // Every write of a day lands only on the version it read. Two saves
        // that read the same version used to both pass the check and the later
        // one buried the earlier without a word; now the later one finds the
        // row moved and either answers 409 or, where the caller sent no
        // version, reads the day again and writes over what is there now. A
        // concurrency token is checked by the UPDATE itself, so it costs no
        // query of its own on a path somebody is typing into.
        modelBuilder.Entity<Day>()
            .Property(day => day.Version)
            .IsConcurrencyToken();

        // The close job asks every minute for the placements nobody has
        // finished with, near today, for everybody. Those are a few weeks of
        // plans against years of worked history, so without an index of their
        // own the whole table was read each minute to find them.
        modelBuilder.Entity<DayShift>()
            .HasIndex(entry => entry.DayId, "IX_DayShifts_Open")
            .HasFilter("NOT \"Worked\" AND NOT \"NeedsCover\" AND \"AutoClosedAtUtc\" IS NULL");

        // The same position recorded twice on one day would double-count.
        modelBuilder.Entity<DaySale>()
            .HasIndex(entry => new { entry.DayId, entry.SalesId })
            .IsUnique();

        // Likewise for a template placed twice on one day.
        modelBuilder.Entity<DayShift>()
            .HasIndex(entry => new { entry.DayId, entry.ShiftId })
            .IsUnique();

        // The join code is how people get in, so it has to be unique.
        modelBuilder.Entity<Team>()
            .HasIndex(team => team.InviteCode)
            .IsUnique();

        // One membership per person per team; joining twice would double them
        // on the rota.
        modelBuilder.Entity<TeamMember>()
            .HasIndex(member => new { member.TeamId, member.UserId })
            .IsUnique();

        // A team made by a release that does not know about the code's age
        // still gets one, and every code that was out before the age was kept
        // starts its week on the day it began to be counted.
        modelBuilder.Entity<Team>()
            .Property(team => team.InviteCodeIssuedAt)
            .HasDefaultValueSql("now()");

        // One request per person per team: asking twice is still asking once.
        modelBuilder.Entity<TeamJoinRequest>()
            .HasIndex(request => new { request.TeamId, request.UserId })
            .IsUnique();

        // A request goes with the team it was for and with the account that made it.
        modelBuilder.Entity<TeamJoinRequest>()
            .HasOne(request => request.Team)
            .WithMany()
            .HasForeignKey(request => request.TeamId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<TeamJoinRequest>()
            .HasOne(request => request.User)
            .WithMany()
            .HasForeignKey(request => request.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        // Deleting an account takes its memberships with it, but never the
        // teams other people are still using.
        modelBuilder.Entity<TeamMember>()
            .HasOne(member => member.User)
            .WithMany()
            .HasForeignKey(member => member.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        // A place taken off somebody's list leaves the team unbound rather
        // than gone: the person is still in it, and sees every shift of
        // theirs there again, as before they bound it.
        modelBuilder.Entity<TeamMember>()
            .HasOne(member => member.Location)
            .WithMany()
            .HasForeignKey(member => member.LocationId)
            .OnDelete(DeleteBehavior.SetNull);

        // One name per person per team: leaving twice keeps the latest.
        modelBuilder.Entity<TeamFormerMember>()
            .HasIndex(former => new { former.TeamId, former.UserId })
            .IsUnique();

        // The name goes with the team, and with the account: somebody who
        // deleted theirs is not kept on as a name in anybody's history.
        modelBuilder.Entity<TeamFormerMember>()
            .HasOne(former => former.Team)
            .WithMany()
            .HasForeignKey(former => former.TeamId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<TeamFormerMember>()
            .HasOne(former => former.User)
            .WithMany()
            .HasForeignKey(former => former.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        // Payout lookups always filter by owner and overlap a date range.
        modelBuilder.Entity<Payout>()
            .HasIndex(payout => new { payout.UserId, payout.PeriodFrom, payout.PeriodTo });

        // One offer per person per shift: raising a hand twice says nothing
        // more than raising it once.
        modelBuilder.Entity<CoverOffer>()
            .HasIndex(offer => new { offer.DayShiftId, offer.ClaimantUserId })
            .IsUnique()
            .HasFilter("\"DayShiftId\" IS NOT NULL");

        // The rota reads offers the same way it reads shifts: this team, this
        // stretch of days.
        modelBuilder.Entity<CoverOffer>()
            .HasIndex(offer => new { offer.TeamId, offer.Date });

        // Deleting the team takes its offers; they mean nothing without it.
        modelBuilder.Entity<CoverOffer>()
            .HasOne(offer => offer.Team)
            .WithMany()
            .HasForeignKey(offer => offer.TeamId)
            .OnDelete(DeleteBehavior.Cascade);

        // An open offer is an offer to take one particular shift, and goes
        // with it whichever way it leaves the calendar: a day saved without
        // it, a template taken off a run of days, a swap, an account closed.
        // An accepted one no longer points at anything and is not touched.
        modelBuilder.Entity<CoverOffer>()
            .HasOne<DayShift>()
            .WithMany()
            .HasForeignKey(offer => offer.DayShiftId)
            .OnDelete(DeleteBehavior.Cascade);

        // A swap gets no such key. It is a record two people read, and a yes
        // claims its row before it reads both shifts afresh, refusing one
        // that is gone (swap.gone); reading the list calls such a swap off.
        // A key would make every save of a day wait on that claim instead.

        // Events are read the same way payouts are: whose, and what overlaps
        // the month on screen.
        modelBuilder.Entity<Event>()
            .HasIndex(item => new { item.UserId, item.StartDate, item.EndDate });

        // One event per name the client gave it. Events made without one, by
        // the web and by older phones, are left out of the index altogether.
        modelBuilder.Entity<Event>()
            .HasIndex(item => new { item.UserId, item.ClientId })
            .IsUnique()
            .HasFilter("\"ClientId\" IS NOT NULL");

        // Deleting an account takes its events with it.
        modelBuilder.Entity<Event>()
            .HasOne(item => item.User)
            .WithMany()
            .HasForeignKey(item => item.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        // Looked up by period whenever a page asks "what am I aiming for over
        // this stretch", which is every load of the statistics page.
        modelBuilder.Entity<Goal>()
            .HasIndex(item => new { item.UserId, item.Period });

        // Two filtered indexes rather than one over all three columns, because
        // Postgres counts NULLs as distinct from each other: a plain unique
        // index on (user, period, anchor) would happily accept a second, third
        // and fourth standing goal for the same period, which is the case it
        // was added to prevent.
        modelBuilder.Entity<Goal>()
            .HasIndex(item => new { item.UserId, item.Period })
            .HasFilter("\"Anchor\" IS NULL")
            .IsUnique();

        modelBuilder.Entity<Goal>()
            .HasIndex(item => new { item.UserId, item.Period, item.Anchor })
            .HasFilter("\"Anchor\" IS NOT NULL")
            .IsUnique();

        modelBuilder.Entity<Goal>()
            .HasOne(item => item.User)
            .WithMany()
            .HasForeignKey(item => item.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        // The token is the whole of an incoming request's identity, so a
        // collision would hand one person's endpoint another person's data.
        modelBuilder.Entity<WebhookEndpoint>()
            .HasIndex(hook => hook.Token)
            .IsUnique();

        // Deleting an account takes its endpoints, and each endpoint takes its
        // log: neither means anything without the other.
        modelBuilder.Entity<WebhookEndpoint>()
            .HasOne(hook => hook.User)
            .WithMany()
            .HasForeignKey(hook => hook.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        // Archiving a template must stay possible while an endpoint points at
        // it, so the default shift is cleared rather than blocking the delete.
        modelBuilder.Entity<WebhookEndpoint>()
            .HasOne(hook => hook.DefaultShift)
            .WithMany()
            .HasForeignKey(hook => hook.DefaultShiftId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<WebhookDelivery>()
            .HasOne(delivery => delivery.Endpoint)
            .WithMany(hook => hook.Deliveries)
            .HasForeignKey(delivery => delivery.EndpointId)
            .OnDelete(DeleteBehavior.Cascade);

        // The log is always read newest first, for one endpoint.
        modelBuilder.Entity<WebhookDelivery>()
            .HasIndex(delivery => new { delivery.EndpointId, delivery.ReceivedAt });

        // What makes a retry harmless. Filtered because most senders give no id
        // of their own, and in Postgres those NULLs would not collide anyway —
        // being explicit says the uniqueness is only claimed where there is a
        // value to claim it for.
        modelBuilder.Entity<WebhookDelivery>()
            .HasIndex(delivery => new { delivery.EndpointId, delivery.ExternalId })
            .IsUnique()
            .HasFilter("\"ExternalId\" IS NOT NULL");

        // Refresh tokens live beside the accounts they belong to, so a sign-in
        // goes with its account in the same statement, and a restore of this
        // one database cannot bring back a session for a person it does not
        // hold. They are stored as HMACs, so the dump they share gives nothing
        // away that a dump of their own did not.
        modelBuilder.Entity<JwtToken>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(token => token.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        // Refresh is a lookup by hash on every session renewal, so this is the
        // hot path. Unique because two rows can never hold the same secret.
        modelBuilder.Entity<JwtToken>()
            .HasIndex(token => token.Token)
            .IsUnique();

        // Expiry sweeps filter on this pair, and its leading column serves the
        // key above.
        modelBuilder.Entity<JwtToken>()
            .HasIndex(token => new { token.UserId, token.ExpiresAt });

        // Rows written by a release that does not know the column yet still
        // get a sign-in of their own.
        modelBuilder.Entity<JwtToken>()
            .Property(token => token.SessionId)
            .HasDefaultValueSql("gen_random_uuid()");

        // Whether a sign-in is still live is asked by this column, once every
        // few seconds per device.
        modelBuilder.Entity<JwtToken>()
            .HasIndex(token => token.SessionId);

        // The daily sweep drops rows long past their expiry for everybody at
        // once, which the pair above cannot serve.
        modelBuilder.Entity<JwtToken>()
            .HasIndex(token => token.ExpiresAt);

        // What used to live in one process for a few minutes or a day: link
        // codes, sign-in tickets, the photo count. Each goes with its account.
        modelBuilder.Entity<TelegramLinkCode>()
            .HasKey(code => code.UserId);
        modelBuilder.Entity<TelegramLinkCode>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(code => code.UserId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<TelegramLinkCode>()
            .HasIndex(code => code.CodeHash);
        modelBuilder.Entity<TelegramLinkCode>()
            .HasIndex(code => code.StartHash);

        modelBuilder.Entity<SignInTicket>()
            .HasKey(ticket => ticket.TicketHash);
        modelBuilder.Entity<SignInTicket>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(ticket => ticket.UserId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<SignInTicket>()
            .HasIndex(ticket => ticket.ExpiresAt);

        modelBuilder.Entity<PhotoReading>()
            .HasKey(reading => new { reading.UserId, reading.Day });
        modelBuilder.Entity<PhotoReading>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(reading => reading.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        // One row per bot; the number is a hash of its token, not a sequence.
        modelBuilder.Entity<TelegramPosition>()
            .HasKey(position => position.Bot);
        modelBuilder.Entity<TelegramPosition>()
            .Property(position => position.Bot)
            .ValueGeneratedNever();

        base.OnModelCreating(modelBuilder);
    }
}
