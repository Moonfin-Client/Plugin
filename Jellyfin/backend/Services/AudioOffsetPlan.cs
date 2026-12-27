using System.Globalization;

namespace Moonfin.Server.Services;

/// <summary>
/// Works out how to remux a title with its audio moved earlier or later, for clients whose player
/// can't delay audio itself (Roku's Video node has no such control). The picture is copied from a
/// keyframe and the sound is read from a point moved by the offset, each into an HLS rendition of
/// its own that starts at zero, so the two meet in the player already offset.
/// </summary>
public static class AudioOffsetPlan
{
    /// <summary>The largest shift a client may ask for, either way.</summary>
    public const int MaxOffsetMs = 10_000;

    public static int ClampOffset(int offsetMs) => Math.Clamp(offsetMs, -MaxOffsetMs, MaxOffsetMs);

    /// <summary>
    /// The points to try opening the file at so copied video starts at or before
    /// <paramref name="target"/>. Copied video can only start on a keyframe, and a seek usually lands on
    /// the one before, but in some containers (MPEG-TS) it lands on the one after, so each next try is
    /// further back.
    /// </summary>
    public static List<double> SeekTries(double target) =>
        new[] { target, target - 3, target - 10, target - 30, 0 }.Select(t => Math.Max(0, t)).Distinct().ToList();

    /// <summary>
    /// The ffmpeg arguments that copy only the picture's first packet from <paramref name="seek"/>, on the
    /// title's own clock. Where a seek lands depends on the container and on B-frames, so it's read from
    /// ffmpeg itself, with the same seek the remux uses, rather than worked out from the keyframes.
    /// </summary>
    public static List<string> FirstFrameArguments(string inputPath, int videoStreamIndex, double seek) =>
    [
        "-hide_banner", "-nostdin", "-loglevel", "error",
        "-ss", Seconds(seek), "-i", inputPath,
        "-map", "0:" + videoStreamIndex.ToString(CultureInfo.InvariantCulture),
        "-c", "copy", "-copyts", "-start_at_zero",
        "-frames:v", "1", "-f", "framecrc", "-",
    ];

    /// <summary>
    /// When the first packet shows, in seconds, from <see cref="FirstFrameArguments"/>'s output: a
    /// <c>#tb 0: num/den</c> line, then <c>stream, dts, pts, ...</c>. Null when nothing was copied.
    /// </summary>
    public static double? ParseFirstFrame(string output)
    {
        double tick = 0;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("#tb 0:", StringComparison.Ordinal))
            {
                var parts = line["#tb 0:".Length..].Split('/');
                if (parts.Length == 2 && TryParse(parts[0], out var num) && TryParse(parts[1], out var den) && den > 0)
                {
                    tick = num / den;
                }
            }
            else if (line.Length > 0 && line[0] != '#')
            {
                var fields = line.Split(',');
                return tick > 0 && fields.Length > 2 && TryParse(fields[2], out var pts) ? Math.Max(0, pts * tick) : null;
            }
        }

        return null;
    }

    /// <summary>How far before the audio's start point the file is opened, so the cut can be made exactly.</summary>
    public const double AudioSeekLeadSeconds = 10;

    /// <summary>
    /// Where in the title to start reading the sound, so that the sound from any moment plays
    /// <paramref name="offsetMs"/> after (or, negative, before) its picture: both renditions count
    /// from zero, and the sound under the picture's first frame comes from <c>start - offset</c>.
    /// Near the start of the file there may be no sound that early, and the rest is made up with
    /// silence (<c>Pad</c>, in seconds).
    /// </summary>
    /// <remarks>
    /// Roku lines an audio rendition up with the video by where each sits in its playlist, not by
    /// timestamps, so the shift has to be in what the audio holds rather than in when it says it plays.
    /// </remarks>
    public static (double Seek, double Pad) AudioStart(double videoStart, int offsetMs)
    {
        var seek = videoStart - offsetMs / 1000.0;
        return seek >= 0 ? (seek, 0) : (0, -seek);
    }

    // Every Roku plays these or passes them through, so they're copied as they are, which keeps
    // Dolby Atmos riding in DD+
    private static readonly HashSet<string> CopyableAudio = new(StringComparer.OrdinalIgnoreCase)
    {
        "ac3", "eac3", "aac",
    };

    public static bool CopiesAudio(string? sourceCodec) => CopyableAudio.Contains(sourceCodec ?? string.Empty);

    /// <summary>AC3 keeps up to 5.1 and plays on every Roku, passed through or decoded.</summary>
    public static (int Channels, string Bitrate) AudioEncoding(int? sourceChannels)
    {
        var channels = Math.Clamp(sourceChannels ?? 2, 1, 6);
        return (channels, channels > 2 ? "640k" : "192k");
    }

    /// <summary>
    /// The ffmpeg arguments for the picture, copied from where a seek to <paramref name="videoSeek"/>
    /// lands (<paramref name="videoStart"/>) into an fMP4 rendition, with the master playlist. Roku plays
    /// fMP4 audio only as a rendition of its own, so the master names the audio as one. The unshifted
    /// audio this also writes is there only so ffmpeg lists both codecs in the master, so it ends up in
    /// the shifted one's codec; <see cref="PointMasterAtShiftedAudio"/> swaps it for the shifted one.
    /// </summary>
    public static List<string> VideoArguments(
        string inputPath,
        int videoStreamIndex,
        int audioStreamIndex,
        string? audioCodec,
        int? audioChannels,
        double videoSeek,
        double videoStart,
        int offsetMs,
        string outputDir)
    {
        var args = new List<string>
        {
            "-hide_banner", "-nostdin", "-loglevel", "error",
            // A remux runs far faster than playback. Reading at twice the speed after the first
            // minute keeps it ahead of the player without writing out the whole title at once.
            "-readrate", "2", "-readrate_initial_burst", "60",
            "-ss", Seconds(videoSeek), "-i", inputPath,
            "-map", "0:" + videoStreamIndex.ToString(CultureInfo.InvariantCulture),
            "-map", "0:" + audioStreamIndex.ToString(CultureInfo.InvariantCulture),
            "-map_metadata", "-1", "-map_chapters", "-1",
            "-c:v", "copy",
        };
        var pad = AudioStart(videoStart, offsetMs).Pad;
        // ffmpeg leaves the video out of the master until it knows a bitrate, and AAC and the picture can
        // both come without one (in MKV), so AAC is encoded here, which gives it one
        args.AddRange(IsAac(audioCodec) && pad <= 0 ? ["-c:a", "aac", "-b:a", "192k"] : AudioCodecArguments(audioCodec, audioChannels, pad));
        args.AddRange(
        [
            "-max_muxing_queue_size", "4096",
            "-f", "hls",
            "-hls_time", SegmentSeconds.ToString(CultureInfo.InvariantCulture),
            // Cut on time rather than on keyframes, so the segments are the ones FullPlaylist lists
            "-hls_flags", "split_by_time",
            "-hls_playlist_type", "event",
            "-hls_segment_type", "fmp4",
            "-hls_fmp4_init_filename", "init_%v.mp4",
            "-hls_segment_filename", Path.Combine(outputDir, "seg_%v_%05d.m4s"),
            "-master_pl_name", PlaylistName,
            "-var_stream_map", "v:0,agroup:aud a:0,agroup:aud,default:yes",
            Path.Combine(outputDir, "stream_%v.m3u8"),
        ]);
        return args;
    }

    /// <summary>The ffmpeg arguments for the shifted sound, read from <see cref="AudioStart"/> into an fMP4 rendition of its own.</summary>
    public static List<string> AudioArguments(
        string inputPath,
        int audioStreamIndex,
        string? audioCodec,
        int? audioChannels,
        double videoStart,
        int offsetMs,
        string outputDir)
    {
        var (seek, pad) = AudioStart(videoStart, offsetMs);
        // Seeking a file lands on the cluster of the keyframe before, and copied audio is never
        // trimmed back to the asked point, so it would start where the picture does whatever the
        // offset. The file is opened a little before the point instead, and an output seek drops
        // the packets up to it exactly.
        var opened = Math.Max(0, seek - AudioSeekLeadSeconds);
        var args = new List<string>
        {
            "-hide_banner", "-nostdin", "-loglevel", "error",
            "-readrate", "2", "-readrate_initial_burst", "60",
            "-ss", Seconds(opened), "-i", inputPath,
            "-ss", Seconds(seek - opened),
            "-map", "0:" + audioStreamIndex.ToString(CultureInfo.InvariantCulture),
            "-map_metadata", "-1", "-map_chapters", "-1",
        };

        if (pad > 0)
        {
            args.AddRange(["-af", "adelay=" + Math.Round(pad * 1000).ToString(CultureInfo.InvariantCulture) + ":all=1"]);
        }

        args.AddRange(AudioCodecArguments(audioCodec, audioChannels, pad));
        args.AddRange(
        [
            "-max_muxing_queue_size", "4096",
            "-f", "hls",
            "-hls_time", SegmentSeconds.ToString(CultureInfo.InvariantCulture),
            // Cut on time rather than on keyframes, so the segments are the ones FullPlaylist lists
            "-hls_flags", "split_by_time",
            "-hls_playlist_type", "event",
            "-hls_segment_type", "fmp4",
            "-hls_fmp4_init_filename", AudioInitName,
            "-hls_segment_filename", Path.Combine(outputDir, "aseg_%05d.m4s"),
            Path.Combine(outputDir, AudioPlaylistName),
        ]);
        return args;
    }

    /// <summary>
    /// Whether the shifted sound has to be encoded rather than copied: its codec isn't one Roku plays, or it
    /// starts with silence, which can't be copied in.
    /// </summary>
    public static bool EncodesAudio(string? audioCodec, double videoStart, int offsetMs) =>
        !CopiesAudio(audioCodec) || AudioStart(videoStart, offsetMs).Pad > 0;

    private static bool IsAac(string? audioCodec) => string.Equals(audioCodec, "aac", StringComparison.OrdinalIgnoreCase);

    private static List<string> AudioCodecArguments(string? audioCodec, int? audioChannels, double pad)
    {
        if (CopiesAudio(audioCodec) && pad <= 0)
        {
            // AAC in MPEG-TS has its headers in the stream, which fMP4 refuses. Any other AAC goes through as it is.
            return IsAac(audioCodec) ? ["-c:a", "copy", "-bsf:a", "aac_adtstoasc"] : ["-c:a", "copy"];
        }

        var (channels, bitrate) = AudioEncoding(audioChannels);
        return ["-c:a", "ac3", "-ac", channels.ToString(CultureInfo.InvariantCulture), "-b:a", bitrate];
    }

    /// <summary>Whether the master names the video, without which there's nothing to play.</summary>
    public static bool ListsVideo(string master) => master.Contains("#EXT-X-STREAM-INF:", StringComparison.Ordinal);

    /// <summary>The master playlist with its audio rendition pointed at the shifted one.</summary>
    public static string PointMasterAtShiftedAudio(string master) =>
        master.Replace("URI=\"stream_1.m3u8\"", "URI=\"" + AudioPlaylistName + "\"", StringComparison.Ordinal);

    /// <summary>How long each segment is. The picture's and the sound's are cut alike.</summary>
    public const int SegmentSeconds = 6;

    /// <summary>
    /// A media playlist of the whole stream, handed out before most of it is made. Roku takes a playlist
    /// that still grows for a live one, where it starts near the end and lines the sound up with the
    /// picture by guesswork, seconds out when their segments differ in length.
    /// </summary>
    public static string FullPlaylist(string playlistName, double totalSeconds)
    {
        var video = playlistName != AudioPlaylistName;
        var text = new System.Text.StringBuilder();
        text.Append("#EXTM3U\n#EXT-X-VERSION:7\n#EXT-X-TARGETDURATION:").Append(SegmentSeconds + 1)
            .Append("\n#EXT-X-MEDIA-SEQUENCE:0\n#EXT-X-PLAYLIST-TYPE:VOD\n#EXT-X-MAP:URI=\"")
            .Append(video ? "init_0.mp4" : AudioInitName).Append("\"\n");
        for (var i = 0; i < SegmentCount(totalSeconds); i++)
        {
            text.Append("#EXTINF:").Append(Seconds(Math.Min(SegmentSeconds, totalSeconds - (i * SegmentSeconds)))).Append(",\n")
                .Append(video ? "seg_0_" : "aseg_").Append(i.ToString("D5", CultureInfo.InvariantCulture)).Append(".m4s\n");
        }

        return text.Append("#EXT-X-ENDLIST\n").ToString();
    }

    public static int SegmentCount(double totalSeconds) => Math.Max(1, (int)Math.Ceiling(totalSeconds / SegmentSeconds));

    /// <summary>The playlist a segment is listed in and its place there, or null when <paramref name="name"/> isn't a segment.</summary>
    public static (string Playlist, int Index)? SegmentOf(string name)
    {
        if (!IsServedFile(name) || !name.EndsWith(".m4s", StringComparison.Ordinal))
        {
            return null;
        }

        var index = int.Parse(name.AsSpan(name.Length - 9, 5), NumberStyles.None, CultureInfo.InvariantCulture);
        return (name.StartsWith("aseg_", StringComparison.Ordinal) ? AudioPlaylistName : MediaPlaylists[0], index);
    }

    /// <summary>
    /// Whether a segment ffmpeg finished without making is only the title's end coming early: its sound and
    /// picture seldom end together, and sound moved earlier runs out sooner.
    /// </summary>
    public static bool MayBeMissing(int index, double totalSeconds) =>
        index < SegmentCount(totalSeconds) && (index + 1) * SegmentSeconds > totalSeconds - 30;

    /// <summary>A segment with nothing in it, which a player goes past where a missing one could stop it.</summary>
    public static byte[] EmptySegment(int index)
    {
        static byte[] Box(string type, params byte[][] parts)
        {
            var body = parts.SelectMany(p => p).ToArray();
            return [.. Number(8 + body.Length), .. System.Text.Encoding.ASCII.GetBytes(type), .. body];
        }

        static byte[] Number(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

        var track = Box(
            "traf",
            Box("tfhd", Number(0x020000), Number(1)),
            Box("tfdt", Number(0), Number(index * SegmentSeconds * 48000)),
            Box("trun", Number(0), Number(0)));
        return
        [
            .. Box("styp", System.Text.Encoding.ASCII.GetBytes("msdh\0\0\0\0msdhmsix")),
            .. Box("moof", Box("mfhd", Number(0), Number(index + 1)), track),
            .. Box("mdat"),
        ];
    }

    /// <summary>The master playlist, which names the video's playlist and the audio's.</summary>
    public const string PlaylistName = "master.m3u8";

    public const string AudioPlaylistName = "audio.m3u8";

    private const string AudioInitName = "audio_init.mp4";

    /// <summary>The video's and the shifted audio's own playlists, which both have to hold a segment before the stream can play.</summary>
    public static readonly string[] MediaPlaylists = ["stream_0.m3u8", AudioPlaylistName];

    private static readonly System.Text.RegularExpressions.Regex ServedFile = new(
        @"^(master\.m3u8|stream_0\.m3u8|init_0\.mp4|seg_0_\d{5}\.m4s|audio\.m3u8|audio_init\.mp4|aseg_\d{5}\.m4s)$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Whether <paramref name="name"/> is one of the files a job writes, so nothing else in its folder can be asked for.</summary>
    public static bool IsServedFile(string name) => ServedFile.IsMatch(name);

    public static string ContentType(string name) =>
        name.EndsWith(".m3u8", StringComparison.Ordinal) ? "application/vnd.apple.mpegurl" : "video/mp4";

    private static string Seconds(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    private static bool TryParse(string s, out double value) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
}
