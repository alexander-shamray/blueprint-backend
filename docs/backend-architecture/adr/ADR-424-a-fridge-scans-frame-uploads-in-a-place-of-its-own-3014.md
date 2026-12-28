# ADR-424 — A fridge scan's frame uploads in a place of its own, and takes a reading place once it has arrived (#3014), amending ADR-369

**Decision.** The host bounds the frames that are arriving apart from the frames it reads. A frame starts in one of
`PhotoScans.MaxUploading` places and moves to one of `PhotoScans.MaxReading` only once its whole JPEG has arrived and
been cleaned. This amends
[ADR-369](ADR-369-a-customer-scans-their-fridge-frame-by-frame-and-no-photo-is-stored-or-enters-a-conversation-2511.md)'s
consequence that a frame's upload holds a reading place.

A host with no place of either kind refuses a frame before it is uploaded, with the 429 and the code it already had. A
frame that arrives to find every reading place taken meanwhile gets the same answer and is not counted against
`PhotoScan.MaxFrames`. A customer still has one frame in hand at a time, arriving or read.

**Why.** An upload that never ends costs its sender nothing, since the daily budget is charged for what the model read.
While an upload held a reading place, sixteen accounts sending slowly kept every other customer's frame from the model.
Now they hold only places to upload in, of which there are three times as many, and a frame that has arrived waits for
none of them.

Ending a customer's scan after a few uploads that time out was rejected. The same thing happens to an honest customer
on a poor connection, and opening another scan is cheap for whoever does it on purpose.

**Consequences.** More accounts can still fill the uploading places, and then no new frame is let in until one ends.
The bound is higher and is not gone; the limit on accounts is the realm's. A frame can now be uploaded and refused,
which spends the customer's data for nothing, though only where the reading places filled within
`PhotoScanEndpoints.UploadTimeout`. The host may hold that many more photos in memory, up to
`PhotoScanEndpoints.MaxFrameBytes` each.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
