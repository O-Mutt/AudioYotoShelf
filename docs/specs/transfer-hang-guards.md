# Spec: transfer hang guards

**Status:** Implemented (issue #184)
**Scope:** the time limits on a book transfer and a card send, how Cancel stops a running job, the
watchdog that fails a job with no progress, and what a server restart does to a running transfer.

## 1. Problem

A transfer could stay "Downloading" for good. Nothing failed it and Cancel could not stop it. The
server has two Hangfire workers for transfers, so one hung job also made card sets and other
transfers wait behind it while they showed "Sending".

- The Audiobookshelf download reads the body after the HttpClient timeout stops applying, so a
  socket that stopped sending held the job for good.
- ffmpeg had no time limit.
- Cancel wrote only the status. The job read it between steps, so it could not stop a download or
  an ffmpeg run in progress.
- Nothing failed a job that stopped reporting.
- A graceful shutdown marked the running transfer Cancelled. Hangfire's re-run then stopped at once,
  and the job reported "Completed" for it.

## 2. Settings

All are in the `Transfer` section (`TransferTimeouts`) and use the `hh:mm:ss` format. Startup fails
on a zero or negative value, and when `StalledAfter` is not longer than `ProgressWriteInterval`.

| Key | Environment alias | Default | What it limits |
| --- | --- | --- | --- |
| `Transfer:DownloadIdleTimeout` | `TRANSFER_DOWNLOAD_IDLE_TIMEOUT` | `00:02:00` | Time with no bytes from Audiobookshelf |
| `Transfer:FfmpegTimeoutFloor` | `TRANSFER_FFMPEG_TIMEOUT_FLOOR` | `00:05:00` | Least time any ffmpeg or ffprobe run gets |
| `Transfer:FfmpegTimeoutPerAudioHour` | — | `00:01:00` | Extra ffmpeg time per hour of audio read, when it copies the audio |
| `Transfer:FfmpegReencodeTimeoutPerAudioHour` | — | `00:10:00` | Extra ffmpeg time per hour of audio, when it re-encodes the audio ([ffmpeg-audio-handling.md](ffmpeg-audio-handling.md)) |
| `Transfer:StalledAfter` | `TRANSFER_STALLED_AFTER` | `00:30:00` | Time with no progress before the watchdog fails a job |
| `Transfer:ProgressWriteInterval` | — | `00:00:30` | Least time between two writes of `LastProgressAt` |

How long a book transfer waits for Yoto to transcode one track is set by the `Transfer:Transcode*`
keys in the same section; see [transcode-stall-recovery.md](transcode-stall-recovery.md).

## 3. Download idle timeout

Both orchestrators copy the download body through `IdleTimeoutCopy`. Each read must return bytes
within `DownloadIdleTimeout`. When it does not, the read is cancelled and the transfer or card fails
with "The Audiobookshelf download stalled: no data arrived for 2 minutes." A slow download that keeps
sending is not limited. Time spent writing to disk does not count.

## 4. ffmpeg time limit

`IProcessRunner.RunAsync` takes a time limit. When it passes, `SystemProcessRunner` kills the whole
process tree and throws `TimeoutException`, and the transfer fails with that message.
`FfmpegChapterExtractor` sets the limit to `FfmpegTimeoutPerAudioHour` for each hour of audio, or
`FfmpegReencodeTimeoutPerAudioHour` when the run re-encodes audio `.m4a` can't hold
([ffmpeg-audio-handling.md](ffmpeg-audio-handling.md)), and never less than `FfmpegTimeoutFloor`:

- A chapter cut that copies reads the input from its start to the chapter's end (`-ss` comes after
  `-i`), so the chapter's end time is the length used. One that re-encodes seeks before `-i` and
  decodes only the chapter, so the chapter's own length is used.
- A merge or a split has no length given, so it uses the longest audio the input files could hold
  at 32 kbps.
- ffprobe and the startup `ffmpeg -version` check get the floor.

A run longer than `StalledAfter` is not failed as stalled while it makes progress (section 6), and a
hung one still ends at this limit.

## 5. Cancel

`TransferRuns` (one per process) holds a `CancellationTokenSource` for each running transfer and
card send, linked to the Hangfire job token. Every step of the run uses that token.
`CancelTransferAsync` writes Cancelled and then cancels the token, so a download or ffmpeg run stops
at once and the worker is free. The job still reads the status between steps, which covers a run in
another process.

The job ends a run as follows:

| What stopped it | Status written | Hangfire |
| --- | --- | --- |
| Cancel | Cancelled | not retried |
| Watchdog | Failed, with the watchdog's reason | not retried (`TransferStalledException`) |
| Server shutdown (job token) | left as it was | the job is requeued and resumes |
| A track Yoto would not transcode | Failed, naming the track | not retried (`TrackTranscodeFailedException`); the person chooses, see [transcode-stall-recovery.md](transcode-stall-recovery.md) |
| Any other exception, including an HttpClient timeout | Failed, with `CanAutoRetry` | retried as set on the job |

Cancel and the watchdog write the status with the row's concurrency token, and the run writes its
end the same way: a status someone else wrote first stands (see
[transcode-stall-recovery.md](transcode-stall-recovery.md), section 6).

## 6. Watchdog

`CardTransfer.LastProgressAt` and `Playlist.LastProgressAt` record the last progress of a run. The
run sets it when it starts. `ProgressHeartbeat` then writes it, at most once per
`ProgressWriteInterval`, through a database context of its own, because progress also arrives from
upload callbacks that are not awaited. A transfer writes it on every live message, each icon, each
downloaded chunk and each transcode status poll Yoto answers, with or without a percentage. A card
send writes it on each downloaded chunk, upload progress report and finished book. The same write stores the run's current step for the
Transfers page (see [transfer-progress.md](transfer-progress.md)).

`TransferWatchdog.FailStalledAsync` marks as Failed, with "No progress for 30 minutes":

- a transfer in DownloadingAudio, UploadingToYoto, AwaitingTranscode, GeneratingIcons or
  CreatingCard;
- a card in Transferring;

whose `LastProgressAt` is older than `StalledAfter`. A row from before the column existed is judged
by `UpdatedAt` (and a card by `StatusChangedAt` first). Pending transfers and Queued cards can wait
for a worker, so they are left alone. The watchdog then interrupts the run if it is in this
process and pushes the change to the Transfers and series pages.

It runs:

- at startup, after the migrations and before the Hangfire server starts;
- every 5 minutes as the recurring job `transfer-watchdog`, on the `maintenance` queue. A second
  Hangfire server with one worker works only that queue, because hung transfers can hold both
  transfer workers.

### ffmpeg progress

Every ffmpeg run that cuts, merges, splits or re-encodes starts with `-progress pipe:1 -nostats`, and
`SystemProcessRunner` hands each line of standard output to the extractor while it reads standard
error in the same time. The extractor reads `out_time_us` (or `out_time_ms`, which is also in
microseconds) and tells the caller only when that output time is later than the last one it
reported. A line with no time ("N/A"), a time that did not move, and a time that went back are not
progress: a hung ffmpeg that keeps printing its block records nothing, and the watchdog fails the run
after `StalledAfter` as before. The runner's own time limit (section 4) still kills it.

Both orchestrators turn each report into a step (see [transfer-progress.md](transfer-progress.md)) and
write it through `ProgressHeartbeat`, so a database write happens at most once per
`ProgressWriteInterval` however many lines ffmpeg prints. A chapter cut, a merge and a split are
covered, for a book transfer, a card send and a card set part. ffprobe runs are short and report nothing.

## 7. Server shutdown and restart

When the Hangfire job token is cancelled, the transfer keeps its status and the job is requeued.
At the next start Hangfire runs it again, the transfer is reset to Pending and carries on, and the
tracks already on Yoto are reused (see [transfer-retry-resilience.md](transfer-retry-resilience.md)).
The book and retry jobs push "Completed" only when the run returned a Completed transfer.

A card send stopped by a shutdown stays Transferring, which the card set job sends again when
Hangfire re-runs it.

A transfer whose last progress is older than `StalledAfter` when the server starts is failed by the
startup check. When Hangfire then runs its job, the run leaves it Failed: a run starts on a Failed
row only after the person presses Retry, or when the last run failed on an error Hangfire retries
by itself (see [transcode-stall-recovery.md](transcode-stall-recovery.md), section 6).

## 8. Known gaps

- Cancel and the watchdog reach a run in another process only through the status it reads at its
  next step. A card send does not read its status between steps, so the watchdog's Failed reaches
  a card send in another process only when that run ends.
