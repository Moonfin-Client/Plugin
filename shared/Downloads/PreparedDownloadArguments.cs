using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Moonfin.Downloads;

/// <summary>Builds the ffmpeg command line that writes one Matroska file holding every track.</summary>
public static class PreparedDownloadArguments
{
    /// <summary>Audio bitrate per track when a conversion names none: Moonfin's High preset.</summary>
    public const int DefaultAudioBitrate = 192000;

    // Jellyfin writes some codec names its own way (PGSSUB, DVDSUB, DVBSUB), so both spellings count.
    private static readonly HashSet<string> MatroskaText = new(StringComparer.OrdinalIgnoreCase)
    {
        "subrip", "srt", "ass", "ssa", "webvtt", "vtt",
    };

    private static readonly HashSet<string> MatroskaPicture = new(StringComparer.OrdinalIgnoreCase)
    {
        "hdmv_pgs_subtitle", "pgssub", "pgs", "dvd_subtitle", "dvdsub", "dvb_subtitle", "dvbsub",
    };

    private static readonly HashSet<string> Utf8Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "utf-8", "utf8", "ascii", "us-ascii",
    };

    private const string NoAutoScale = " -noautoscale";

    private static readonly Regex LanguageCode = new("^[A-Za-z]{2,3}$", RegexOptions.CultureInvariant);

    // Character set names such as windows-1252 or ISO-8859-1; anything else is not passed on.
    private static readonly Regex CharacterSetName = new("^[A-Za-z0-9][A-Za-z0-9._:+-]*$", RegexOptions.CultureInvariant);

    /// <summary>
    /// False only for Original with no audio or subtitle file beside the video: the server's
    /// own download already sends that file whole.
    /// </summary>
    public static bool NeedsPreparation(DownloadSource source, DownloadPreset preset) =>
        !preset.IsOriginal || Plan(source).Files.Count > 0;

    public static string Build(DownloadSource source, DownloadPreset preset, string outputPath, ConvertedVideo? video = null)
    {
        var plan = Plan(source);
        var converted = preset.IsOriginal ? null : video ?? SoftwareVideo(source, preset);
        var input = converted?.InputArguments ?? Input(source.Path);

        // Jellyfin ends its input arguments with -noautoscale when a hardware decoder reads the
        // film. That is an output option: placed before the files beside the video, ffmpeg takes
        // it for an option of the next input and stops.
        var afterInputs = string.Empty;
        if (input.EndsWith(NoAutoScale, StringComparison.Ordinal))
        {
            input = input.Substring(0, input.Length - NoAutoScale.Length);
            afterInputs = NoAutoScale.Trim();
        }

        var args = new List<string> { "-hide_banner -nostdin -loglevel error", input };

        foreach (var file in plan.Files)
        {
            if (file.CharacterSet is { } characterSet)
            {
                args.Add("-sub_charenc " + characterSet);
            }

            args.Add(Input(file.Path));
        }

        args.Add(afterInputs);

        args.AddRange(plan.Tracks.Select(t => "-map " + t.Map));
        args.Add("-map 0:t?");

        if (converted is null)
        {
            args.Add("-c copy");
        }
        else
        {
            args.Add(converted.VideoArguments);
            args.Add(string.Format(
                CultureInfo.InvariantCulture,
                "-c:a aac -ac 2 -b:a {0}",
                preset.AudioBitrate ?? DefaultAudioBitrate));
            args.Add("-c:s copy");
        }

        foreach (var track in plan.Tracks.Where(t => t.SubtitleEncoder is not null))
        {
            args.Add("-c:" + track.Specifier + " " + track.SubtitleEncoder);
        }

        foreach (var track in plan.Tracks.Where(t => t.Source.IsExternal))
        {
            args.AddRange(ExternalTrackArguments(track));
        }

        // ffmpeg marks the first track of each type as default when none it copies is, unless
        // any disposition is given by hand. A subtitle file always gets one above; otherwise a
        // no-op change on the video keeps every copied flag as the film has it.
        if (!plan.Tracks.Any(t => t.Source.IsExternal) && plan.Tracks.Any(t => t.Source.Kind == DownloadTrackKind.Video))
        {
            args.Add("-disposition:v:0 -attached_pic");
        }

        args.Add("-progress pipe:1 -nostats -f matroska -y " + Quote(outputPath));

        return string.Join(" ", args.Where(a => a.Length > 0));
    }

    /// <summary>
    /// The video half of a conversion when the server's own encoder settings cannot be used:
    /// software H.264 at the preset's bitrate, never above the film's own, and width.
    /// </summary>
    public static ConvertedVideo SoftwareVideo(DownloadSource source, DownloadPreset preset)
    {
        var video = new StringBuilder("-codec:v:0 libx264 -preset veryfast");
        var bitrate = VideoBitrate(source, preset);
        if (bitrate is { } b)
        {
            video.Append(CultureInfo.InvariantCulture, $" -b:v {b} -maxrate {b} -bufsize {2L * b}");
        }
        else
        {
            video.Append(" -crf 23");
        }

        video.Append(" -vf \"");
        if (preset.MaxWidth is { } width)
        {
            video.Append(CultureInfo.InvariantCulture, $"scale=trunc(min(iw\\,{width})/2)*2:-2,");
        }

        video.Append("format=yuv420p\"");

        return new ConvertedVideo { InputArguments = Input(source.Path), VideoArguments = video.ToString() };
    }

    /// <summary>
    /// Quotes one argument so it reaches ffmpeg unchanged after .NET splits the command line,
    /// which follows the Windows rules on every system: a quote is escaped with a backslash,
    /// and backslashes are doubled only where they come right before a quote.
    /// </summary>
    public static string Quote(string value)
    {
        var quoted = new StringBuilder("\"");
        var backslashes = 0;
        foreach (var c in value)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }

            if (c == '"')
            {
                quoted.Append('\\', (backslashes * 2) + 1);
            }
            else
            {
                quoted.Append('\\', backslashes);
            }

            backslashes = 0;
            quoted.Append(c);
        }

        quoted.Append('\\', backslashes * 2);
        quoted.Append('"');
        return quoted.ToString();
    }

    internal static int? VideoBitrate(DownloadSource source, DownloadPreset preset)
    {
        var own = source.Tracks.FirstOrDefault(t => t.Kind == DownloadTrackKind.Video && !t.IsExternal)?.BitRate;
        return (preset.MaxVideoBitrate, own) switch
        {
            ({ } max, { } film) => Math.Min(max, film),
            ({ } max, null) => max,
            _ => null,
        };
    }

    internal static DownloadPlan Plan(DownloadSource source)
    {
        var tracks = source.Tracks;
        var embeddedPosition = new Dictionary<DownloadTrack, int>();
        var position = 0;
        foreach (var track in tracks)
        {
            // Jellyfin counts a track's place among the tracks of its own file, the way ffmpeg
            // numbers them; tracks inside the video have no path of their own.
            if (!track.IsExternal)
            {
                embeddedPosition[track] = position++;
            }
        }

        bool Kept(DownloadTrack t) => t.Kind switch
        {
            DownloadTrackKind.Video or DownloadTrackKind.Audio => true,
            DownloadTrackKind.Subtitle => t.IsTextSubtitle || MatroskaPicture.Contains(t.Codec ?? string.Empty),
            _ => false,
        };

        var video = tracks.FirstOrDefault(t => t.Kind == DownloadTrackKind.Video && !t.IsExternal);
        var embeddedAudio = tracks.Where(t => t.Kind == DownloadTrackKind.Audio && !t.IsExternal);
        var externalAudio = tracks.Where(t => t.Kind == DownloadTrackKind.Audio && t.IsExternal && !string.IsNullOrEmpty(t.Path));
        var embeddedSubtitles = tracks.Where(t => t.Kind == DownloadTrackKind.Subtitle && !t.IsExternal && Kept(t));
        var externalSubtitles = tracks.Where(t => t.Kind == DownloadTrackKind.Subtitle && t.IsExternal && !string.IsNullOrEmpty(t.Path) && Kept(t));

        var files = new List<DownloadInputFile>();
        var fileIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var track in externalAudio.Concat(externalSubtitles))
        {
            if (!fileIndex.ContainsKey(track.Path!))
            {
                fileIndex[track.Path!] = files.Count + 1;
                files.Add(new DownloadInputFile(track.Path!, ReadCharacterSet(track)));
            }
        }

        // Jellyfin lists only the streams of one kind from a file beside the video and renumbers
        // them, so such a track is reached by its place among that file's tracks of its kind.
        string ExternalMap(DownloadTrack track, string kind)
        {
            var sameKind = tracks.Where(t => t.IsExternal && t.Kind == track.Kind && string.Equals(t.Path, track.Path, StringComparison.Ordinal)).ToList();
            return fileIndex[track.Path!].ToString(CultureInfo.InvariantCulture) + ":" + kind + ":" +
                   sameKind.IndexOf(track).ToString(CultureInfo.InvariantCulture);
        }

        string Map(DownloadTrack track, string kind) =>
            track.IsExternal ? ExternalMap(track, kind) : "0:" + embeddedPosition[track].ToString(CultureInfo.InvariantCulture);

        var planned = new List<PlannedTrack>();
        if (video is not null)
        {
            planned.Add(new PlannedTrack(video, Map(video, "v"), "v:0", null));
        }

        var audioCount = 0;
        foreach (var track in embeddedAudio.Concat(externalAudio))
        {
            planned.Add(new PlannedTrack(track, Map(track, "a"), "a:" + audioCount++.ToString(CultureInfo.InvariantCulture), null));
        }

        var subtitleCount = 0;
        foreach (var track in embeddedSubtitles.Concat(externalSubtitles))
        {
            var map = Map(track, "s");
            planned.Add(new PlannedTrack(track, map, "s:" + subtitleCount++.ToString(CultureInfo.InvariantCulture), SubtitleEncoder(track)));
        }

        return new DownloadPlan(files, planned);
    }

    private static string? ReadCharacterSet(DownloadTrack track) =>
        track.IsTextSubtitle
        && track.CharacterSet is { } name
        && CharacterSetName.IsMatch(name)
        && !Utf8Names.Contains(name)
            ? track.CharacterSet
            : null;

    // Null keeps the track as it is. A text track Matroska cannot hold becomes SubRip; a file
    // read in another character set is written again in its own format, now in UTF-8.
    private static string? SubtitleEncoder(DownloadTrack track)
    {
        if (!track.IsTextSubtitle)
        {
            return null;
        }

        var codec = track.Codec ?? string.Empty;
        if (!MatroskaText.Contains(codec))
        {
            return "srt";
        }

        if (track.IsExternal && ReadCharacterSet(track) is not null)
        {
            return codec.ToLowerInvariant() switch
            {
                "ass" or "ssa" => "ass",
                "webvtt" or "vtt" => "webvtt",
                _ => "srt",
            };
        }

        return null;
    }

    private static IEnumerable<string> ExternalTrackArguments(PlannedTrack track)
    {
        var source = track.Source;
        if (source.Language is { } language && LanguageCode.IsMatch(language))
        {
            yield return "-metadata:s:" + track.Specifier + " language=" + language.ToLowerInvariant();
        }

        if (!string.IsNullOrWhiteSpace(source.Title))
        {
            yield return "-metadata:s:" + track.Specifier + " " + Quote("title=" + source.Title);
        }

        var flags = new List<string>();
        if (source.IsDefault)
        {
            flags.Add("default");
        }

        if (source.IsForced)
        {
            flags.Add("forced");
        }

        if (source.IsHearingImpaired)
        {
            flags.Add("hearing_impaired");
        }

        yield return "-disposition:" + track.Specifier + " " + (flags.Count == 0 ? "0" : string.Join("+", flags));
    }

    private static string Input(string path) => "-i file:" + Quote(path);

    internal sealed record DownloadInputFile(string Path, string? CharacterSet);

    /// <summary>One track written to the file: where ffmpeg reads it and its place in the output.</summary>
    internal sealed record PlannedTrack(DownloadTrack Source, string Map, string Specifier, string? SubtitleEncoder);

    /// <summary>The extra input files, in ffmpeg's input order after the video, and every track kept.</summary>
    internal sealed record DownloadPlan(IReadOnlyList<DownloadInputFile> Files, IReadOnlyList<PlannedTrack> Tracks);
}
