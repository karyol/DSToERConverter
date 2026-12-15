# Pipeline portu

## Kolejność etapów

1. Rozpakowanie źródła (WitchyBND) — DS3.
2. `FlverConv` — konwersja FLVER, audyt, gate weryfikacji.
3. `MatClone` — klonowanie materiałów.
4. `anibnd` — szkielet i animacje.
5. `behbnd` — behavior (opcjonalnie).
6. Pakowanie chrbnd.
7. `ParamPorter` — klon `NpcParam` na `<ID>0000`.
8. Dostawa do projektu.

`FlverConv` **musi** być przed pakowaniem.

## Zasoby — jedno miejsce

| Co | Gdzie | W repo |
|---|---|---|
| `matmap.csv` | `data/matmap.csv` | tak |
| mapa kości | `data/bones/<src>-<donor>.csv` | tak |
| audit + run log | `data/logs/` | tak |
| dumpy FLVER, `api.txt` | `data/dumps/` | tak |
| wejścia/wyjścia FLVER | `data/work/` | nie |
| paczki, `regulation.ported.bin` | `data/out/` | nie |
| tekstury (`tpf`) | `$ds3\chr\c<src>.texbnd.dcx` | WitchyBND, tpf w środku |

Ścieżki do `matmap.csv` i `data/` są absolutne, liczone od katalogu, w którym leży `matmap.csv`
(`Settings.Resolve`). Katalog roboczy procesu nie ma znaczenia.

## Narzędzia

Wszystkie projekty budują się do `bin\` w korzeniu repo (`build.ps1`). `Settings.Resolve`
szuka `FlverConv.exe` i `PortKit.exe` najpierw w `AppContext.BaseDirectory`, potem w górę drzewa.
Nie ma ręcznego wpisywania ścieżek.

## Argumenty FlverConv

FlverConv <in.flver> <out.flver> <matmap.csv> [--model NNNN] [--audit plik]
[--bones-map plik] [--no-hash] [--rename-dummies] [--attach-orphans]
[--rebuild-links] [--dump-mats]

Pipeline zawsze przekazuje: `--model`, `--audit`, `--dump-mats`, `--rename-dummies`,
`--attach-orphans` i `--bones-map` ze `Settings`.

`--attach-master` nie istnieje — `--attach-orphans` sam kieruje siatki na `Master`,
`hood` na `Head`, a kości szmat na `Spine2`. Węzeł 0 nigdy nie jest przepinowany.

## Argumenty matclone

matclone --matmap <csv> --er \<dir> --out \<dir> --model <id> --src <ds3.flver> --donor <id>

`--src` to **źródłowy** FLVER DS3, nie skonwertowany — klucze matmapy są nazwami MTD z DS3.

## Kody wyjścia

| Kod | Znaczenie | Reakcja pipeline |
|---|---|---|
| 0 | OK | kontynuuj |
| 1 | weryfikacja nie przeszła | przerwij, pokaż linie `FAIL` |
| 2 | złe argumenty, brak pliku wejściowego, błąd matmapy lub bones-map | przerwij |
| 3 | liczba węzłów > `short.MaxValue` | przerwij |

Dodatkowo linia wyjścia zawierająca `FAIL` blokuje etap niezależnie od kodu.

## Settings

- `DataDir`, `MatMap` — wyliczane automatycznie
- `FlverConv`, `PortKit` — wyliczane automatycznie z `bin\`
- `BonesMap` — wyliczane z `data/bones/<src>-<donor>.csv`
- `DonorId`, `IdFrom`, `IdTo`

`Settings.Validate()` sprawdza komplet przed startem; brakujące pozycje zatrzymują pipeline z listą powodów.

## Etap tekstur (osobno od chrbnd)

1. Skopiuj `c<src>.texbnd.dcx` do `data\out\texbnd\` — WitchyBND rozpakowuje obok pliku,
   więc nie ruszamy katalogu gry.
2. `tpfrename --flver <src.flver> --tpf <tpf z texbnd> --mats <out mat> --out <out.tpf>`.
3. Spakuj TPF do `c<dst>_h.texbnd.dcx` o układzie wpisów skopiowanym z donorskiego
   `c<donor>_h.texbnd.dcx`.
4. **TPF nie trafia do katalogu pakowanego jako chrbnd.** W chrbnd siedzi tylko flver,
   anibnd i behbnd.

## Sprzątanie

Kopie robocze w `data\out\texbnd\` i `data\out\mat\` są jednorazowe — docelowo sprząta je
kod na końcu etapu. Katalog gry pozostaje nietknięty.