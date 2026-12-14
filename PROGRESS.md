# Stan

## Kontekst

Port Pontiffa Sulyvahna `c5140` (DS3) -> `c9010` (ER), pipeline C#/WinForms `PortGui`.
Donor: `c2130` (Morgott). Docelowy `NpcParam` `90100000`, `chr\c9010.chrbnd.dcx`.
Srodowisko: WitchyBND, UXM, Smithbox, SoulsFormatsNEXT, Oodle w `lib/`.

Repo: https://github.com/karyol/DSToERConverter (branch `master`).
Uklad: `src/` projekty, `data/` zasoby i logi, `lib/` zaleznosci, `bin/` wynik budowy (ignorowany).
Komunikaty narzedzi po angielsku (znaki spoza ASCII psuly skrypty).

## Ustalenia o formacie ER (wazne)

- ER **nie ma** luznych `.matxml` ani `.matbin`; wszystko w `material\allmaterial.matbinbnd.dcx`.
- MTD w ER: `N:\GR\data\Material\mtd\Chr\matxml\C[cXXXX]_<czesc>.matxml`, `gxIdx` 0.
- Tekstury w FLVER sa puste; material definiuje matbin (stringi UTF-16).
- ER chrbnd **nie zawiera** `.tpf`; tekstury ida do `cXXXX_h.texbnd.dcx` / `_l.texbnd.dcx`.
- ER chrbnd ma wlasny format hkx (`cXXXX.hkx`, `cXXXX_c.hkx`) — DS3-owe pliki zawieszaja wczytywanie.
- Szkielet ER lezy w chrbnd, nie w anibnd.

## Zrobione

- `FlverConv`: flagi wg struktury, matmap z wildcardami i kolumna donor, naprawa nazw UTF-16,
  synteza `NameHash`, attach, `--rebuild-links`, audyt UTF-8 bez BOM, indeksy przez `S(int)`.
- Format MTD i puste tekstury zgodne z ER; `Verify` 23 testy, wszystkie przechodza na c9010.
- `MatClone`: dopasowanie po nazwie przed MTD, odczyt z `allmaterial.matbinbnd.dcx`,
  podmiany UTF-16 (`c2130`->`c9010`, `SourcePath`), `--ext matbin`, czyszczenie katalogu wyjscia.
- `TpfRename`: mapowanie sufiksow DS3->ER, dekodowanie UTF-16 z offsetow 0/1, deduplikacja nazw.
- `MatList`, `TpfList` (diagnostyka), `AniBnd` czyta szkielet donora z chrbnd.
- `build.ps1` z kopiowaniem Oodle, wspolny `bin/`, `Settings` sam znajduje narzedzia i `data/`.
- Matmapa zmapowana na realne materialy: miecze `_metal`/`WP_A_0123_metal`, cialo `_body`/`Skin`,
  zbroja `_armor_e`/`Eye`, `_armor_cloth`/`fabric_cloth`, skrzydla `_wings`/`Cloak`.
- Chrbnd budowany na kontenerze ER (`c2130`), hkx donora, FLVER podmieniony.
- Model wczytuje sie w Model Editorze Smithboxa.

## Otwarte

- Zwis gry na ekranie wczytywania — diagnoza w toku (podejrzenie: anibnd bez donora, brak texbnd).
- Brak `c9010_h.texbnd.dcx` — model renderuje sie czarno.
- `initialShadingGroup` dzieli matbin z materialem miecza — do potwierdzenia.
- Deduplikacja tekstur zlepia skrzydla ze zbroja (te same nazwy u donora).
- File Browser Smithboxa nie listuje zawartosci chrbnd, mimo ze Model Editor go otwiera.

## Nastepne

1. `anibnd` z donorem, podmiana w modzie, test w grze.
2. Jesli nadal zwis: zdjecie `behbnd`, potem paramow, az do izolacji.
3. `c9010_h.texbnd.dcx` z naszym TPF na kontenerze donora.
4. Dopiero potem paramy, AI, retarget animacji.

## Fakty

- `c3010` nie istnieje w DS3; odpowiedniki `c1100`, `c5010`.
- Tekstury DS3 sa w `c5140.texbnd.dcx`, nie w chrbnd.
- Dumpy wejsciowe bywaja puste lub UTF-16 — uzywac audytu.

## 2026-12-14 — Etap 1, runda 4: hashe domknięte, zostały nazwy i matmapa

Stan po przebudowie z poprawkami (attach → rename → bones-map → rozbijanie kolizji,
wspólne `DummyHash` w `HashDummies` i `Verify`):

- hashe dummy: **0 złych** na 92 — temat zamknięty, oba miejsca liczą tą samą funkcją
- kolizja `Throw_Target1` rozbita: 1 zachowuje nazwę, 115 dostaje `Throw_Target1_115`
- `Head` (72) przeżył rename, `hood` podpięty na 72, `fga00135` na 19
- 14 osieroconych węzłów podpiętych, w tym meshe 97/100/101/106 na 0
- FAIL zduplikowanych nazw: **1 grupa** (`?0?0?0?0?0?00`) — rename objął tylko
  `dummyParents`, a 98/99/104/105 to kości pomocnicze szmat, których żaden dummy
  nie wskazuje, więc zostały z nazwami-śmieciami
- matmapa: **0 dopasowań na 6 materiałów**, mimo kluczy `C[ARSN].mtd` — parser
  wymagał 3 kolumn, a CSV ma 2, więc odrzucił każdą linię

Poprawki naniesione: rename po wszystkich węzłach (Dummy* / znaki spoza ASCII / `?` /
duplikat), `DisambiguateNodeNames` powtarzany do pełnej unikalności, `gx` opcjonalny,
`Verify` wypisuje indeksy duplikatów. Do potwierdzenia po przebudowie.

## 2026-12-14 — Etap 1, runda 5: struktura i nazwy CZYSTE, matmapa do naprawy

Audyt w całości zielony — 10/10 OK, w tym 0 zduplikowanych nazw i 0 złych hashy
na 92 dummy. Nazwy-śmieci 98/99/104/105 przemianowane na Dummy_r03..r06,
`Head` nietknięty, kaptur na 72, `fga00135` na 19.

Jedyny otwarty punkt: **matmapa odrzucona w całości** (`0 wpisów, pominięto 5 linii`).
Przyczyna: plik ma cztery kolumny `nazwa;MTD;ścieżka;gx`, a parser czytał kolumnę 1
jako ścieżkę. Wszystkie 6 materiałów poszło na nieistniejące ścieżki zastępcze
`Chr\c9010\c9010_matN.matxml`.

Poprawka: parser rozpoznaje format po zawartości — kolumna ze ścieżką jest celem,
ostatnia liczbowa to gx, kolumny `*.mtd` to aliasy, kolumna 0 to nazwa materiału
(chyba że kończy się na `.mtd`, wtedy klucz MTD). Do potwierdzenia.

## 2026-12-14 — Etap 1, runda 6: matmapa dopasowana, wykryty błąd komentarzy

Audyt 10/10 OK, w tym 0 duplikatów i 0 złych hashy. Matmapa wreszcie się ładuje,
ale wiersz `#00# wings` był zjadany jako komentarz (linia zaczyna się od `#`),
przez co skrzydła trafiały po aliasie MTD od `07 - Default` w `fabric_norich`
zamiast we własny `Fabric_fur_cloth`.

Poprawka: komentarz rozpoznawany tylko jako linia z `#` bez `;`.
Oczekiwane po przebudowie: 10 wpisów, 6/6 dopasowań po nazwie, gx0=5, gx1=1.

Uwagi na etap renderu (nie blokują etapu A):
- `Master -> L_Hip` daje korzeń o nazwie `L_Hip` z `Pelvis` jako dzieckiem,
  odwrotnie niż u donora — przy animacjach może dojść podwójna transformacja
- mat0 i mat5 dzielą matbin 0 (odziedziczone po źródle), więc miecz dostanie
  parametry tkaniny