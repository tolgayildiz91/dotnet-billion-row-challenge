# Input and canonical output

The dataset is UTF-8 and each record contains a station name, a semicolon, and one signed-range temperature. Station names occupy 1–100 UTF-8 bytes and contain neither the separator nor line terminators. Names are compared without case folding or Unicode normalization. A leading U+FEFF is treated as station data. Generated files carry no BOM.

A temperature has an optional minus sign, one or two ASCII integer digits, a decimal point, and exactly one ASCII fractional digit. Its range is −99.9 to 99.9 °C. LF and CRLF records and an unterminated final record are supported. The generated workload uses LF. Empty input returns an empty map.

Output is a UTF-8, BOM-free map with one final LF. It sorts the station names using ordinal UTF-16 ordering, matching Java String.compareTo. Each value lists minimum, arithmetic mean, and maximum separated by slashes. Every number has one fractional decimal digit. The mean is rounded to the nearest tenth, with exact ties toward positive infinity and zero formatted as 0.0. This follows Java Math.round midpoint direction on exact arithmetic.

Gunnar Morling's baseline accumulates binary doubles and rounds the accumulated sum to tenths before dividing and rounding the mean. Intermediate binary rounding can therefore differ from the exact decimal contract at a midpoint. Java's Windows output uses CRLF and requires explicit UTF-8 for byte comparisons after normalizing its final line ending.

Sources: [original challenge](https://github.com/gunnarmorling/1brc) and [original Java baseline](https://github.com/gunnarmorling/1brc/blob/db064194be375edc02d6dbcd21268ad40f7e2869/src/main/java/dev/morling/onebrc/CalculateAverage_baseline.java).
