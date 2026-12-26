package adapter

import "testing"

func TestWindowsProcessKey(t *testing.T) {
	for _, tc := range []struct {
		left, right string
		equal       bool
	}{
		{`C:\Apps\Wave.exe`, `c:\apps\wave.EXE`, true},
		{"ПРИМЕР.exe", "пример.exe", true},
		{"Éditeur.exe", "éditeur.exe", true},
		{"Σ.exe", "ς.exe", true},
		{"ı.exe", "I.exe", false},
		{"ſ.exe", "S.exe", false},
		{"ß.exe", "ss.exe", false},
		{"É.exe", "E\u0301.exe", false},
		{`C:\App\Wave.exe`, `D:\App\Wave.exe`, false},
	} {
		if (ProcessKey(tc.left) == ProcessKey(tc.right)) != tc.equal {
			t.Errorf("unexpected Windows equivalence for %q and %q", tc.left, tc.right)
		}
	}
}
