# Where the grouped downloads list stops

Written at 03:30 on 15 Dec 2026, at the point the list was switched to groups and proven to compile and pass the
gates, and before the interaction work that touches it.

## What is in, and proven

- The list is fed by groups (`QueueGrouping.Of`, `src/Downseed.Core/QueueGrouping.cs`), with five tests in
  `tests/Downseed.Core.Tests/QueueGroupingTests.cs` that hold the two rules: progress weighted by bytes, and the
  group's one control worded for what it will do.
- The header is `GroupHeaderVm` (`src/Downseed.App/GroupHeaderVm.cs`) and the template is the `ListView.GroupStyle`
  in `src/Downseed.App/ShellView.xaml`. Its numbers are re-read in `PaintRowWords`, on the same paint that writes a
  row's words, so a header and its members cannot disagree.
- The group control calls `GroupControl_Click`, which acts on every member of that group and nothing else.
- The paint path, the selection paint and the column-width pass find a row's container by the row
  (`RowsList.ContainerFromItem(_rows[i])`) rather than by its index. That was the prerequisite: by index, the first
  group container answered for the first row.
- Green: run 49438349694 (gates) on `ea8c9c9`.

## Where the remaining work starts

1. **Selection and keyboard still mean "the selected row".** *(Read through on 15 Dec, 05:50: every one of the four
   places below is already group-safe once a container is found by its item - `SelectedItem` and `ClickedItem` are
   members, `ScrollIntoView` takes the item, and the bulk commands count `_rows`. What has not been done is a run with
   two groups and a keyboard driving it, which is item 4.)*
   `RowsList.SelectedItem` is a `DownloadRowVm`, which is still right - it is a member. What has not been re-read is
   everything that assumes the selected row is the list's unit:
   - `RowsList_ItemClick` (ShellView.xaml.cs ~3090)
   - `RowsList_KeyDown` (~3097), where Enter opens a finished file
   - `RowsList_SelectionChanged` (~2940), which paints the selection border by walking `_rows`
   - `UpdateBulkActions` (~3631), which counts what the bulk commands can act on
   None of these is known to be wrong; none has been read against groups either. That is the first hour.

2. **Per-member controls sit behind each member's own overflow.**
   The member rows keep `OverflowButton_Click` and their own ⋮, so per-member controls are already under the group's
   card rather than beside its header, which is the decision that was made. What is not decided or built is whether
   the group header also needs an overflow of its own.

3. **Nothing about the grouped list has been photographed.**
   The still sent to the parent was the proposal (`src/Downseed.App/QueueGroupsProposal.cs`, shots harness only,
   nothing wired). The wired list has never been looked at. `SeedStates` in ShellView.xaml.cs now seeds three
   episodes of one series beside a film so the design stills show a real group; `01-downloads-states.png` from the
   shots run is the frame to read.

4. **The list has never been driven with two groups and a live engine.**
   A grouped list whose members are moving is the case the paint path exists for, and no run has covered it.
