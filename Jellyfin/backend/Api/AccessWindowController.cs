using System.Collections;
using System.Net.Mime;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moonfin.Server.Helpers;

namespace Moonfin.Server.Api;

/// <summary>
/// Whether the signed in user's access schedule lets them in right now, and how long until that
/// changes. Jellyfin judges the schedule against the server's local time, so a client in another
/// time zone can't work this out itself. This answers it with the same rule Jellyfin enforces,
/// as relative durations a client can set a timer from without knowing the server's clock.
/// </summary>
[ApiController]
[Route("Moonfin")]
[Produces(MediaTypeNames.Application.Json)]
public class AccessWindowController : ControllerBase
{
    private readonly IServiceProvider _services;

    public AccessWindowController(IServiceProvider services)
    {
        _services = services;
    }

    /// <summary>The user's access window: allowed now, and seconds until it closes or next opens.</summary>
    /// <remarks>
    /// Skips the access-schedule check: a user outside their hours is exactly the one whose client
    /// needs to know when the account next opens.
    /// </remarks>
    [HttpGet("AccessWindow")]
    [Authorize(Policy = "IgnoreParentalControl")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status501NotImplemented)]
    public ActionResult<AccessWindowResponse> GetAccessWindow()
    {
        // Jellyfin doesn't hold administrators to a schedule
        if (this.IsAdminFromClaims())
        {
            return Ok(new AccessWindowResponse { Allowed = true });
        }

        var userId = this.GetUserIdFromClaims();
        if (userId is not { } id || id == Guid.Empty)
        {
            return BadRequest();
        }

        var user = UserReflection.ResolveUser(_services, id);
        var entries = user == null ? null : ReadSchedule(user);
        if (entries == null)
        {
            // Not Implemented, like a plugin without the endpoint, so clients judge it themselves
            return Problem("The user's access schedule couldn't be read on this server version.", statusCode: StatusCodes.Status501NotImplemented);
        }

        return Ok(Evaluate(entries, DateTimeOffset.UtcNow, TimeZoneInfo.Local));
    }

    /// <summary>
    /// The user's access schedule entries, read by name because Jellyfin's User and AccessSchedule
    /// types moved between 10.10 and 10.11. Null when they can't be read.
    /// </summary>
    internal static List<ScheduleEntry>? ReadSchedule(object user)
    {
        try
        {
            if (user.GetType().GetProperty("AccessSchedules")?.GetValue(user) is not IEnumerable schedules)
            {
                return null;
            }

            var entries = new List<ScheduleEntry>();
            foreach (var schedule in schedules)
            {
                var type = schedule.GetType();
                var day = type.GetProperty("DayOfWeek")?.GetValue(schedule)?.ToString();
                var start = type.GetProperty("StartHour")?.GetValue(schedule);
                var end = type.GetProperty("EndHour")?.GetValue(schedule);
                if (day == null || start == null || end == null)
                {
                    return null;
                }

                entries.Add(new ScheduleEntry(day, Convert.ToDouble(start), Convert.ToDouble(end)));
            }

            return entries;
        }
        catch
        {
            return null;
        }
    }

    // Long enough to find any change. The schedule repeats every week, but a daylight saving change can
    // skip one week's window entirely (Sunday 02:30-02:45 never happens on New York's spring-forward
    // night), so the next change can be two weeks away.
    private static readonly TimeSpan LookAhead = TimeSpan.FromDays(15);

    /// <summary>
    /// The access window at <paramref name="now"/> for a server in <paramref name="zone"/>, with the
    /// time until it changes, left out when it doesn't change within <see cref="LookAhead"/>. It steps
    /// through whole minutes of UTC and then narrows down to the tick. The hours Jellyfin's dashboard
    /// offers and the clock changes all land on whole minutes, so every window is found, even the
    /// single tick a clock change can bring round again at an entry's end.
    /// </summary>
    internal static AccessWindowResponse Evaluate(IReadOnlyList<ScheduleEntry> entries, DateTimeOffset now, TimeZoneInfo zone)
    {
        var allowed = IsAllowed(entries, now, zone);
        var response = new AccessWindowResponse { Allowed = allowed };
        var low = now;
        var thisMinute = now.UtcTicks - (now.UtcTicks % TimeSpan.TicksPerMinute);
        for (var minute = 1; entries.Count > 0 && minute <= LookAhead.TotalMinutes; minute++)
        {
            var high = new DateTimeOffset(thisMinute + (minute * TimeSpan.TicksPerMinute), TimeSpan.Zero);
            if (IsAllowed(entries, high, zone) == allowed)
            {
                low = high;
                continue;
            }

            while (high.UtcTicks - low.UtcTicks > 1)
            {
                var middle = low.AddTicks((high.UtcTicks - low.UtcTicks) / 2);
                (low, high) = IsAllowed(entries, middle, zone) == allowed ? (middle, high) : (low, middle);
            }

            // Rounded up, so a timer set from it never fires before the change
            var seconds = (long)Math.Ceiling((high - now).TotalSeconds);
            if (allowed)
            {
                response.SecondsUntilClose = seconds;
            }
            else
            {
                response.SecondsUntilOpen = seconds;
            }

            break;
        }

        return response;
    }

    /// <summary>
    /// Jellyfin's rule (UserEntityExtensions.IsParentalScheduleAllowed) on the server's clock: allowed
    /// with no entries, or when an entry covers the local day and the local hour is between its start
    /// and end, both included.
    /// </summary>
    internal static bool IsAllowed(IReadOnlyList<ScheduleEntry> entries, DateTimeOffset instant, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(instant, zone).DateTime;
        var hour = local.TimeOfDay.TotalHours;
        return entries.Count == 0 || entries.Any(e => e.Covers(local.DayOfWeek) && hour >= e.StartHour && hour <= e.EndHour);
    }
}

/// <summary>One access schedule entry: a day name as Jellyfin's DynamicDayOfWeek writes it, and the hours.</summary>
internal readonly record struct ScheduleEntry(string Day, double StartHour, double EndHour)
{
    /// <summary>Jellyfin's DayOfWeekHelper.Contains.</summary>
    public bool Covers(DayOfWeek day) => Day switch
    {
        "Everyday" => true,
        "Weekday" => day is >= DayOfWeek.Monday and <= DayOfWeek.Friday,
        "Weekend" => day is DayOfWeek.Saturday or DayOfWeek.Sunday,
        _ => Enum.TryParse<DayOfWeek>(Day, out var named) && named == day,
    };
}

public class AccessWindowResponse
{
    /// <summary>True when the user's schedule lets them in now. Always true for an administrator or a user with no schedule.</summary>
    [JsonPropertyName("allowed")]
    public bool Allowed { get; set; }

    /// <summary>
    /// When allowed, seconds until the schedule closes, rounded up. Left out when allowed with no
    /// schedule, or when it doesn't close within two weeks (open all week).
    /// </summary>
    [JsonPropertyName("secondsUntilClose")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? SecondsUntilClose { get; set; }

    /// <summary>
    /// When not allowed, seconds until the schedule next opens, rounded up. Left out when it
    /// doesn't open within two weeks (an entry that never opens).
    /// </summary>
    [JsonPropertyName("secondsUntilOpen")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? SecondsUntilOpen { get; set; }
}
