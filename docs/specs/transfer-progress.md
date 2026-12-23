# Spec: transfer progress on the Transfers page

**Status:** Implemented (issue #186)
**Scope:** what the Transfers page shows about a running book transfer or card set send: the
current step, the time of the last progress, the current track's bar and the no-progress warning.

## 1. Problem

The page showed a percent and a bar. The step and "Updated Xs ago" came only from live messages
received since the page loaded, so a page opened during a quiet phase showed only the bar.

- A single-file book sent one message at 5%, then nothing until every chapter was cut.
- In the upload phase one track moves the bar about 1.3%, and one track can take 30 minutes.
- A card set showed "Sending" while its cards waited in the queue, and a card send reported nothing
  while it ran.

## 2. Stored step and last progress

`CardTransfer.CurrentStep` and `Playlist.CurrentStep` (migration `AddCurrentStep`, nullable
`varchar(256)`) hold what the run last said it is doing. `ProgressHeartbeat` writes the step with
`LastProgressAt` (see [transfer-hang-guards.md](transfer-hang-guards.md)), at most once per
`ProgressWriteInterval`, so both can be up to 30 seconds behind the live message. A book transfer
also saves the step of each new status with the status. The step is cleared when the run starts
and when it completes.

`TransferResponse` and each card of `CardSetSendResponse` (`GET /api/cardsets/sends`) carry
`currentStep` and `lastProgressAt`.

## 3. Book transfer steps

| Phase | Bar | Step |
| --- | --- | --- |
| Whole-file download of a single-file book | 5% to 12% by bytes | "Downloading audio from Audiobookshelf… 45%" |
| Download with no announced size | stays at 5% | "Downloading audio from Audiobookshelf… 120 MB" (in tens of MB) |
| Chapter cut | 12% to 20% by chapter | "Cutting chapter 12 of 39 (35%)", or "Re-encoding chapter 12 of 39 (35%)" when the audio is re-encoded |
| Split of a long track | unchanged | "Splitting track 2/23 into 3 parts (35%)", or "Re-encoding track 2/23 into 3 parts (35%)" |
| Upload | 20% to 70% by track | unchanged: "Transcoding track 3/39 on Yoto… 45%" |
| Transcode with no percentage from Yoto | unchanged | "Waiting for Yoto to transcode track 3/39 (12 min)", see [transcode-stall-recovery.md](transcode-stall-recovery.md) |

A live message goes out only when the words change, so a download sends at most about 100.

While ffmpeg runs, the percent is how far its output time is through the length the output will have,
in steps of 5, so one run sends at most about 20 live messages. It is left out when the length is not
known: a merge or split of a file ffprobe can't time. Each report is also a heartbeat, so the stored
step follows the run too. ffmpeg's output time must advance for a report to exist, so a stuck ffmpeg
shows the same words, no new "Last progress" time and, after 10 minutes, the warning (section 5).

## 4. Card send steps

A card of a set pushes `CardSetProgress` with `currentStep` and status `Transferring` each time
its step changes: "Book 2 of 3: downloading from Audiobookshelf", "cutting chapter 4 of 12",
"joining the audio files", "splitting a long track", "uploading track 4 of 9" (with ", part 2 of 3"
for a split track), "transcoding track 4 of 9 on Yoto… 45%", and "Creating the Yoto card". A card
with one book has no "Book 1 of 1:" in front. A card outside a set stores its step and pushes
nothing.

While ffmpeg runs, the cut, join and split steps end with its progress in the same way as a book
transfer's: "cutting chapter 4 of 12 (35%)", "re-encoding the audio files (35%)", "splitting a long
track (35%)".

A step push can arrive after the push that the card is on Yoto. Pages therefore never take a
status from a step push: the Transfers page moves only a Queued card to Transferring on one, and
the series page re-reads its set on a step push only for a card it does not know or still shows
as Queued.

## 5. Transfers page

For each running transfer, under the bar:

- a thin second bar with the current track's percent while Yoto transcodes it (from the live track
  states; a progressbar named "Track 3 of 39, Chapter 3");
- the step: the live one, or `currentStep` until the first live message;
- "Last progress 4m ago": the later of the last live message and `lastProgressAt`;
- after 10 minutes with no progress, amber text "No progress for 12 minutes" instead. The
  watchdog fails the transfer at 30 minutes.

A Pending transfer shows "Waiting to start", with no time and no warning, because it can wait
behind another transfer. When the live updates pause, the page drops what it heard live and shows
the stored values that its polls read.

A card set row shows "Waiting to start" instead of "Sending" while every card not yet on Yoto is
Queued, with no pulsing dot. While a card is Transferring the row shows "Sending card 2 of 3 ·" and
that card's step, with its last progress or the same warning.

No step change is announced to a screen reader. The page's polite live region still announces only
a transfer or set that ends.
