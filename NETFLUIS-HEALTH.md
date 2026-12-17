# Netfluis media health

Open the administrator account menu and select **Media health**. Refresh reads the current index. It does not initiate a library rescan.

- **Suggested numbering** compares the index to filename patterns for absolute numbers, air dates followed by episode numbers, numbered titles and season folders. Gaps use the suggested numbers. Series with mixed editions or incomplete absolute sequences can still have gaps. Existing library entries are not bulk edited. The library resolver applies these rules when filling missing numbers or during a forced metadata refresh.
- **Find exact copies** compares actual sizes across local movies and episodes, then SHA-256 of the first 64 KiB, then SHA-256 of the entire file for matching candidates. A match can be an intentional duplicate or hard link. Verify which episode the content represents before taking action.
- **Verify flagged files** decodes items with missing video, audio or duration. **Verify** repeats a check for one listed file.
- **Deep scan** decodes the first non-cover video and all audio tracks sequentially using the configured FFmpeg, with output discarded. It can take days. A decode failure can also indicate an unsupported codec or an unreadable file. A successful decode cannot detect all forms of truncation or incorrect content.

Only one job runs at a time. Closing the dashboard leaves the scan running. Stop cancels it. Results are in memory until server restart. A new copy scan replaces the previous copy results. Decoding a file successfully clears its previous failure. Missing files, inaccessible files, remote paths, stream shortcuts and timeouts count as skipped. Check skipped counts before interpreting results.

The administrator endpoints are GET /Netfluis/Health and GET /Netfluis/Integrity, POST /Netfluis/Integrity?mode=duplicates|suspects|all|item (item requires itemId), and POST /Netfluis/Integrity/Stop. The server resolves paths from the media index. The scanner never renames, repairs or deletes media.
