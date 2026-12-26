package adapter

import (
	"strings"
	"unicode"
)

// ProcessKey follows .NET's ordinal, case-insensitive executable matching.
// No locale, expansion, normalization or filesystem lookup is involved.
// Dotless i and long s must stay distinct from ASCII I and S.
func ProcessKey(path string) string {
	return strings.Map(func(r rune) rune {
		if r == '\u0131' || r == '\u017f' {
			return r
		}
		return unicode.ToUpper(r)
	}, path)
}
