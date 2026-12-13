"""The paths the gates read by name, in one place.

Three gates read the copy catalogue by path: style-check for the duplicate keys, a11y-check for the Arabic/English
parity and the reason sentences, bind-check for the strings it holds the window to. Each used to spell the path out
itself, so when the catalogue moved from Downseed.Core to Downseed.Copy all three went on reading the old address and
the first thing to notice was CI dying on a missing file. A move should be one line.

Import it as a sibling module: `from gate_paths import CATALOGUE`. The gates are run as `python3 tools/<gate>.py`, so
the script's own directory is on the path.
"""

# The copy catalogue: the Arabic and English sentences the window shows, keyed by catalogue key.
CATALOGUE = "src/Downseed.Copy/Text.cs"
