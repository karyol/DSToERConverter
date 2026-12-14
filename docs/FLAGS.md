# Flagi nodów FLVER

Ustalone empirycznie na dumpie c2130 (Morgott) i c5140 (Pontiff). Wartości:

| Wartość | Znaczenie |
|---|---|
| 1 | `Disabled` |
| 2 | `DummyOwner` |
| 4 | `Mesh` |
| 8 | `Bone` |
| 10 | `Bone` + `DummyOwner` |

## Reguły nadawania

1. Blok końcowy węzłów, który w źródle ma `Disabled`, dostaje `Disabled` — granica liczona od końca listy (`FindDisabledBlockStart`).
2. Węzeł wskazany przez `Mesh.NodeIndex` dostaje `Mesh`, **nigdy** `Bone`.
3. `DummyOwner` idzie na węzeł, który jest rodzicem dummy'ego (`Dummy.ParentBoneIndex`) albo celem przypięcia (`Dummy.AttachBoneIndex`). Wariant permisywny — brak flagi psuje dummy, nadmiarowa flaga nic nie robi.
4. `DummyOwner` nie trafia na liście `BoneOnlyHints` (palce, oczy, usta, rzęsy, brew, nozdrza, uszy, obojczyk, łokieć, skrzydło).
5. `DummyOwner` obecne w źródle jest zachowywane niezależnie od reguł 3–4.
6. Zero węzłów z flagą `0` po konwersji.

## Siatki

Siatka z `parent = -1` ma transformację w przestrzeni modelu. Przypięcie jej do kości z własną transformacją daje podwójne przekształcenie. Siatki idą **wyłącznie na `Master` (0)**.

## Typy pól

`FLVER.Node` i `FLVER2.SkeletonSet.Bone` trzymają indeksy jako **`short`**. Każdy zapis z `int` przez `S(int)` z kontrolą zakresu.

`FLVER.Dummy`: `ReferenceID` (`short`), `NameHash` (`int`, CRC32 nazwy), `ParentBoneIndex` (`short`, domyślnie -1), `AttachBoneIndex` (`short`, domyślnie -1), `UsesAttachBoneIndex`, `UseUpwardVector`, `Unk30` (tylko Sekiro, zachować).

`Dummy` **nie ma** pola `Name`. Nazwę zastępuje `NameHash`; porównanie przez `Crc32(nazwa)`. Kontrola implementacji: `Crc32("Dmypoly_SFX_死亡全身") == 0x66917631`.

## Hashe dummy

`HashDummies` liczy `Crc32($"{nazwa_rodzica}_{ReferenceID}")`, `root` przy `ParentBoneIndex < 0`, wynik `0` podnoszony do `1`. `Verify` liczy dokładnie tą samą funkcją (`DummyHash`) — nie ma drugiej implementacji, więc rozjazd jest niemożliwy. Hash liczy się **po** wszystkich zmianach nazw.

## SkeletonSet

`BaseSkeleton` i `AllSkeletons` mają po jednym `Bone` na węzeł, `Bone.NodeIndex == pozycja`, indeksy skopiowane z noda. `Bone` nie ma transformacji — te zostają na `Node`.

## Nazwy

DS3 potrafi trzymać nazwy jako UTF-16 w pliku czytanym bajtowo. Naprawa: składanie bajtów przez `shift_jis`, odrzucenie wyników pustych, usuwanie NUL. Resztkowe śmieci (`?0?0?0?0?0?00`, `Dummy_",g`) są normalne i nie da się ich odzyskać.

`--rename-dummies` przemianowuje na `Dummy_rNN` węzeł, którego nazwa zaczyna się od `Dummy`, zawiera znaki spoza ASCII lub `?`, albo jest duplikatem. Czyste nazwy (`Head`, `Spine2`, `weapon1`, `Body_Model`) zostają nietknięte.

**`--rename-dummies` NIE może opierać się na `AttachBoneIndex`.** Prawie każda kość jest czyimś attach-targetem; gdy filtr obejmuje attach-targety, rename zjada cały szkielet (`Master`, `Pelvis`, `Head`, skrzydła) i mapa kości nie ma już czego dopasować. `dummyParents` (rodzic + attach) służy tylko do flag `DummyOwner`.

`--bones-map` to osobny mechanizm: przemianowuje kości na nazwy donora. Kolizje po mapowaniu rozbija `DisambiguateNodeNames`, zachowując nazwę kanoniczną przy węźle żywym (`Throw_Target1` zostaje na 1, `Throw_Target1_115` dostaje nieaktywny 115).

## Materiały

Pole `MTD` w DS3 zawiera **literalne** nawiasy, np. `N:\FDP\data\Material\mtd\character\C[ARSN].mtd`. Dopasowanie normalizuje nawiasy po obu stronach i rozwija klasę na warianty (`CA.mtd`, `CR.mtd`, …).

Cel w ER: `N:\GR\data\Material\mtd\Chr\matxml\cXXXX_<nazwa>.matxml`, z nazwą bez nawiasów. Klucz po nazwie materiału ma pierwszeństwo przed kluczem MTD, bo mat0 i mat5 dzielą ten sam klucz.

`gxIdx`: 0 metal/broń, 1 skóra/twarz/szata, 2 efekty/kryształ.

`matbin` dzielony tylko przy **identycznej ścieżce MTD**, nie przy identycznym kluczu źródłowym.