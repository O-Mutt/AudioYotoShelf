# Spec: how ffmpeg handles a book's audio

**Status:** Implemented ([#234](https://github.com/O-Mutt/AudioYotoShelf/issues/234))
**Scope:** what `FfmpegChapterExtractor` keeps of a source file, when it copies the audio and when
it re-encodes it, for chapter cuts, merges and splits.

## 1. Problem

Every ffmpeg command used `-c copy` with no `-map`, into `.m4a`. ffmpeg writes `.m4a` (and `.m4b`,
`.mp4`) with its `ipod`/`mp4` muxers, which hold AAC and ALAC but not E-AC-3, MP3 or Opus. A
single-file Harry Potter Full-Cast m4b, whose audio is E-AC-3 (Dolby Digital Plus with Atmos, 5.1,
768 kb/s) with a data track and cover art, failed at its first chapter:

```
[ipod @ 0x...] Could not find tag for codec eac3 in stream #1, codec not currently supported in container
FFmpeg chapter extraction failed with exit code 234
```

Without `-map`, ffmpeg also carried the cover art across, which is why the error names stream #1.

## 2. What every command keeps

Chapter extraction, the concat merge and the split all map only the first audio stream
(`-map 0:a:0`). Cover art and data tracks never reach the output.

## 3. Copy or re-encode

Before running ffmpeg, the extractor reads the input's first audio stream with the same ffprobe run
that reads a file's length (`-select_streams a:0 -show_entries stream=codec_name,channels:format=duration`).
For a merge, the first input stands for all of them: the concat demuxer needs one codec throughout.

| Output | First audio stream | Codec options |
| --- | --- | --- |
| `.m4a`, `.m4b`, `.mp4` | AAC or ALAC | `-c copy`, as fast as before |
| `.m4a`, `.m4b`, `.mp4` | anything else (E-AC-3, MP3, Opus, …), or ffprobe can't name it | `-c:a aac -b:a 128k`, plus `-ac 2` when the source has more than two channels or ffprobe can't say |
| any other format | not probed | `-c copy` |

Every transfer writes `.m4a`. Yoto stores audio at about 65 to 96 kbps and its players are stereo,
so a 5.1 or Atmos source re-encoded to 128 kbps stereo AAC loses nothing audible. A mono source stays
mono.

MP3 falls in the re-encode row too: the `ipod` muxer refuses it, so a single-file MP3 book with
chapters, or MP3 files merged into one track, failed the same way before this.

## 4. Seeking and time limits

A copy cuts a chapter with `-ss` after `-i`, which reads the input from its start, so its time limit
is for the audio up to the chapter's end. A re-encode would decode all of that audio for every
chapter, so it seeks before the input (`-ss <start> -i <input> -t <length>`) and decodes only the
chapter.

A re-encode runs at tens of times real time on a small server, not the thousands a copy does, so
it gets `Transfer:FfmpegReencodeTimeoutPerAudioHour` (default 10 minutes) per hour of audio instead
of `Transfer:FfmpegTimeoutPerAudioHour` (1 minute), never less than the floor. See
[transfer-hang-guards.md](transfer-hang-guards.md).

## 5. Progress

Every command also gets `-progress pipe:1 -nostats`, so ffmpeg prints its output time on standard
output while it runs, and the extractor reports it with whether the run re-encodes. The length that
turns the time into a percent is the chapter's length for a cut, the length ffprobe reads from the
input for a split, and the sum of the inputs' lengths for a merge. See
[transfer-hang-guards.md](transfer-hang-guards.md).
