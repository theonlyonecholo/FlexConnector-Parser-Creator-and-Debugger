# Visual design

## Implemented in 2.7.1

The application mark combines brackets with three log lines on a navy tile.
It is an original project graphic, not an official connector logo.

Native windows use the bundled PNG and the Windows executable includes a
multi-resolution ICO (16–256 pixels). Desktop environments control whether
window icons are displayed. The Linux executable does not install a desktop
launcher automatically.

Action buttons use original vector paths, with a consistent stroke and color.
Visible labels are retained; icons do not replace accessible button names.
The shared button helper covers the main window, submessages, mappings, testing,
catalogs and help. Buttons still wrap at narrower widths.
No icon fonts, external asset services or network requests are used.

## Layout and action audit in 2.7.3

All application action buttons now receive vector icons, including previous/next,
new/edit, format insertion and confirmation choices. Native controls such as
checkboxes, dropdowns and scrollbars keep their standard indicators.
Labels no longer repeat arrows or leading plus signs supplied by the icons.
Keyboard shortcuts, dialog ellipses and actual format/regex syntax remain.

Button captions can wrap; dynamically inserted actions use the same margins as
existing buttons. Mapping removal actions have sufficient column width.
Submessage tabs use shorter labels, the sidebar keeps a brief instruction with
full details in its tooltip/help, and diagnostic text has a scrollable height
limit. This leaves room for results in compact windows. The ID preview retains
the minimum height required by the 2.7.2 mouse-selection crash fix.

The native UI regression suite captures normal and minimum-size windows, checks
non-scrollable input/button bounds, verifies action-icon coverage and checks that
compact submessage results retain useful height. Scrollable content may extend
within its own scrolling viewport. Checks run on Windows and Ubuntu/WSLg;
macOS runtime behavior and other display scales have not been verified.

Assets: `csharp/ParserDesigner.CrossPlatform/Assets/app-icon.svg`, `.png`, `.ico`.
Regeneration: `python scripts/generate-app-icon.py` with Pillow installed.
Runtime builds use the committed assets and do not require Python or Pillow.
Action vector paths live in `Icons.cs`.

## Implemented in 2.8.6

- **Grouped main actions.** File, Parser and Testing captions with thin separators
  in one wrapping toolbar. A caption stays with its first command, so the toolbar
  keeps the same number of rows at the 880 × 700 minimum window size.
- **Structured event preview.** A searchable field table (field, value, set by,
  schema check) with Trace, Diagnostics and JSON tabs.
- **Theme and density.** Light, Dark or System theme and Comfortable or Compact
  density, chosen in the header and saved per user (`appearance.properties`).
  Colors are theme resources in `Appearance.cs` (window, editors, cards, header,
  icons, status and check text); controls bind to them, so switching is live.
  Capture highlight colors are the same in both themes, with dark text.
  Comfortable keeps the original 34 px controls; Compact uses 27 px controls and
  tighter list rows and tabs.
- **Quieter submessage sidebar.** Smaller commands; each definition shows its
  pattern count and each pattern a muted regex preview; definitions collapse
  (double-click, Left/Right, Collapse all / Expand all). Usage guidance moved to
  the tooltip and Help.

## Suggested next changes — not implemented

1. **Resizable editor panes.** Let users adjust the message, regex and configuration
   areas; remember sizes and restore a useful default.
2. **Before/after history in the event preview.** Expand a field row to show
   every stage that changed it.
3. **Clear status badges.** Combine color with words and symbols for Match,
   Partial, Error and Incomplete. A legend should explain that partial highlighting
   is an estimate, not proof of the first failing character.
4. **Route badges in the submessage sidebar.** Mark the definition and pattern that
   won the last test.
5. **Overflow menu at small widths** for infrequent commands.
