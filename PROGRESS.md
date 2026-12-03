# Stan

## Kontekst

Port Pontiffa Sulyvahna `c5140` (DS3) -> `c9010` (ER), pipeline C#/WinForms `PortGui`.
Donor: `c2130` (Morgott). Docelowy `NpcParam` `90100000`, `chr\c9010.chrbnd.dcx`.
Srodowisko: WitchyBND, UXM, Smithbox, SoulsFormatsNEXT.

Repo: https://github.com/karyol/DSToERConverter (branch `master`).
Uklad: `src/` projekty, `data/` zasoby i logi, `lib/` zaleznosci, `bin/` wynik budowy (ignorowany).
Logi narzedzi: angielskie (unikanie znakow spoza ASCII w skryptach i konsoli).

## Zrobione

- `FlverConv`: flagi wg struktury, matmap z wildcardami, naprawa nazw UTF-16, synteza `NameHash`,
  attach, `--rebuild-links`, audyt UTF-8 bez BOM, indeksy przez `S(int)`, siatki tylko na `Master`.
- Format MTD zgodny z ER: `N:\GR\data\Material\mtd\Chr\matxml\C[cXXXX]_<czesc>.matxml`, `gxIdx` 0,
  sciezki tekstur w FLVER czyszczone (material definiuje matbin).
- `MatClone`: dopasowanie po nazwie przed MTD, odczyt materialow z `allmaterial.matbinbnd.dcx`,
  podmiana `c2130`->`c9010` na bajtach matbin, `--ext` (domyslnie matbin), lanscuch zapasowy.
- `MatList` do listowania wpisow archiwum materialow.
- `SoulsFormats.dll` w `lib/`, wspolny `bin/`, `build.ps1`, `Settings` sam znajduje narzedzia i `data/`.
- Oodle (`oo2core_6_win64.dll`) w `lib/`, kopiowane do `bin/` przez `build.ps1`.
- Etap A przeszedl na starej wersji: 126 wezlow, 18 `Disabled`, 6 siatek, 6 materialow, 92 dummy,
  zero osieroconych, hashe niezerowe.

## Otwarte

- Nazwy wpisow donora `c2130` nieznane -> uruchomic `matlist`, ustawic lanscuch na realne nazwy.
- Etap A nie powtorzony po zmianie formatu MTD i czyszczeniu tekstur.
- Wpisy TPF nie sa przemianowywane: matbin wskazuje `c9010_*`, TPF z DS3 ma `c5140_*`.
- Luzne `.matbin` trzeba dopakowac do `material.matbinbnd.dcx`; ER nie czyta ich z `mod\material`.
- `--attach-orphans` vs `--attach-master` — ocena wizualna, wybor domyslnego.
- `initialShadingGroup` dzieli matbin z `05 - Default` — do potwierdzenia.

## Następne

1. `build.ps1` + `matlist --filter 2130`, wyslac liste.
2. Etap A od nowa, przeglad audytu.
3. Etap B, przeglad `data/logs/c9010.matclone.log`.
4. TPF + pakowanie materialow.
5. Kontrola w Smithboxie, potem end-to-end przez `PortGui` na `c1100`, potem `c5140`.

## Fakty

- `c3010` nie istnieje w DS3; odpowiedniki `c1100`, `c5010`.
- ER nie ma luznych `.matxml`/`.matbin` — wszystko w `material\allmaterial.matbinbnd.dcx`.
- Dumpy wejsciowe bywaja puste lub UTF-16 — uzywac audytu.