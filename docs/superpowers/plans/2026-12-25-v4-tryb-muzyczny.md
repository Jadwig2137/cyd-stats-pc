# CYD Stats v4: tryb muzyczny

## Context

Wersja 3.0.1 domknęła stabilność. Na v4 wybrany został tryb muzyczny: strona Media pokazuje tekst piosenki zsynchronizowany z utworem (japoński w romaji), widmo dźwięku na żywo i kolor wzięty z okładki. Projekt ma już sesję mediów Windows, okładki i zapis romaji, więc nie trzeba nowego sprzętu ani uprawnień administratora.

```
 MEDIA // LYRICS    21:37      USB LIVE     y 0–27
 [okładka 56×56]  tytuł / wykonawca / pasek y 32–87
  poprzedni wers                            y 92
  BIEŻĄCY WERS (do 2 linii, 20 px)          y 110–157
  następny wers                             y 159
 ▂▅▇▆▃▂▄▆▇▅▃▁▂▅▆▇▅▃▂▄▆▅▃▂▁▃▅▄▂▁             y 180–201
  HOME    TRENDS   [MEDIA]    SETTINGS      y 204–239
```

## Decyzje

- **Przełączanie:** dotknięcie górnej części strony Media (y < 150, dziś nieużywane) włącza widok z tekstem. Dotknięcie treści w tym widoku wraca do obecnego widoku z przyciskami. Wybór zostaje w pamięci ekranu.
- **Teksty są domyślnie wyłączone**, tak jak pogoda, bo tytuł, wykonawca, album i długość utworu trafiają do lrclib.net. User-Agent zawiera tylko `CydStats/<wersja>`, bez adresu repozytorium.
- **Widmo działa tylko przez USB.** Przez Wi-Fi miejsce na nie zostaje puste, bo HTTP jest na to za wolne. Aplikacja wysyła wyłącznie 32 poziomy głośności, nigdy dźwięk.
- **Protokół zostaje w wersji 2.** Nowe pola są dodatkowe, więc stary firmware i stara aplikacja nadal działają.
- **Bez migracji:** folder `%LOCALAPPDATA%\CydStats\v3`, wpis autostartu i nazwa blokady jednej instancji zostają. Na „v4” zmieniają się tylko widoczne napisy.

## Zadania

Praca na osobnej gałęzi, test przed kodem, jeden commit na zadanie.

### 1. Dokładna pozycja utworu
`Media.Now` jest odpytywane co 2 s, a telemetria wysyła zapisaną pozycję co 1 s, więc może być spóźniona o ok. 2 s. Dla paska postępu to drobiazg, dla tekstu błąd.
- `Media.cs`: `Track` zapamiętuje moment odczytu, tempo odtwarzania i oryginalne (niezromanizowane) metadane.
- `Sender.cs`: przed `Payload` pozycja jest przesuwana do bieżącej chwili, gdy utwór gra, z limitem do jego długości.
- Test w `TelemetryTests.cs`: gra, pauza, koniec utworu.

### 2. Pobieranie tekstów
- Nowy `CydStats/Lyrics.cs`: `GET https://lrclib.net/api/get` z oryginalnymi metadanymi, parser LRC (kilka znaczników w wierszu, sortowanie), a każdy wers przez istniejące `Media.Text()`.
- Osobne zadanie w `Sender.Run` pobiera tekst po zmianie utworu. Timeout 8 s, pamięć ostatnich 20 utworów (także „nie znaleziono”), przy 429 respektuje `Retry-After`. Spóźniony wynik poprzedniego utworu jest odrzucany.
- Gdy większość znaków zamieniłaby się w `?` (np. koreański, cyrylica), tekst jest traktowany jako niedostępny.
- Telemetria dostaje `media.lyrics`: okno do 6 wersów `{t, text}` wokół bieżącej pozycji. Ekran sam przełącza wersy między pakietami, więc nie trzeba nowego endpointu ani pamięci tekstów na płytce.
- `Settings.cs`: sekcja `Music` (`lyrics` = false, `spectrum` = true, `lyrics_offset_ms` = 0, zakres ±5000), pola w `Pages.cs` → Sources, wpis w `config/settings.example.json`.
- Testy `LyricsTests.cs`: parser, 404, utwór instrumentalny, 429, zmiana utworu w trakcie pobierania, okno wersów.

### 3. Widok tekstu w firmware
- Nowy `src/lyrics_window.h` bez zależności od Arduino: wybór wersu dla danej pozycji. Test hosta obok `tests/firmware/touch_gate_test.cpp` i krok w `ci.yml`.
- `main.ino`: odczyt `media.lyrics` w `applyTelemetry` (błędne wersy są pomijane, pakiet nie jest odrzucany), rysowanie widoku, zawijanie wersu do 2 linii, dotyk, flaga `RENDER_MEDIA_LYRICS` w `render_scheduler.h`. `drawArtwork` rysuje już okładkę 56×56.
- Brak tekstu: napis `No synced lyrics`, reszta widoku działa. Przy utracie połączenia wers stoi w miejscu, jak dziś pasek postępu.
- Dodać nowy nagłówek do listy w `Firmware.Stage` i do `FirmwareTests.cs`, inaczej kompilacja z aplikacji przestanie działać.

### 4. Kolor z okładki
- Nowy `CydStats/CoverColor.cs`: dominujący nasycony kolor, rozjaśniony do kontrastu co najmniej 4,5:1 na ciemnych panelach; szara okładka daje `null`. Wysyłany jako `media.accent` (RGB565).
- Firmware używa go w treści strony Media: pasek postępu, ramka okładki, bieżący wers, widmo. Motyw `monochrome` go ignoruje.

### 5. Widmo dźwięku
- Nowy `CydStats/Spectrum.cs`: przechwytywanie dźwięku systemowego przez WASAPI loopback (pakiet `NAudio.Wasapi`, wersję przypiąć), FFT, 32 pasma logarytmiczne. Cisza opada do zera; zmiana urządzenia audio wznawia pomiar po 5 s.
- `Transport.cs`: ramka USB typu 12, wysyłana bez potwierdzenia i tylko wtedy, gdy `/status` zgłasza możliwość `audio_spectrum`. Stary firmware jej nie dostaje.
- `Sender.Run`: pętla co 50 ms dla widma, telemetria nadal co 1 s według zegara. Port USB nadal obsługuje tylko ta pętla.
- Firmware rysuje tylko zmienione słupki, najwyżej co 50 ms. Przy `reduced_motion` widmo jest ukryte.

### 6. Wydanie 4.0.0
- Wersja w `main.ino`, `CydStats.csproj` i `test_firmware_source.py`; napisy „v4” w `MainWindow.xaml`, `MainWindow.xaml.cs`, `Pages.cs`.
- `README.md` (w tym co trafia do LRCLIB), `docs/device.md`, `docs/verification.md` oraz `DESIGN.md` z nowym widokiem i widmem jako wyjątkiem od zasady minimalnego ruchu.
- W liście pomysłów usunąć „Start/stop nadajnika z zasobnika” (już istnieje) i dopisać odłożone: tryb gry, pilot do pokoju, maskotka, alert temperatury CPU.

## Weryfikacja

1. `.\publish.ps1` (testy C#, publikacja, self-test).
2. Z `legacy/python`: `python -m unittest discover -s tests -p "test_*.py"`.
3. Test hosta dla `lyrics_window.h` i `pio run -e cyd-2432s028`; zapisać użycie flash i RAM (dziś 69,3% i 20,5%).
4. Na płytce, wyniki do `docs/verification.md`:
   - utwór japoński i polski: wers zmienia się zgodnie z muzyką, także po przewinięciu i pauzie;
   - utwór bez tekstu, szybka zmiana kilku utworów, brak internetu;
   - widmo przez USB jest płynne, a dotyk i dane działają normalnie; przez Wi-Fi reszta widoku działa bez widma;
   - RESET płytki i odłączenie USB w trakcie odtwarzania;
   - 30 minut odtwarzania: `min_free_heap` stabilne, `serial_crc_errors` nie rośnie.
5. Zgodność: aplikacja v4 z firmware 3.0.1 i odwrotnie.

## Kontrakt (wspólny dla wszystkich części)

### Telemetria, sekcja `media` (pola dodatkowe, protokół 2)

| Pole | Wartość |
| --- | --- |
| `lyrics` | brak lub `null`: funkcja wyłączona albo stara aplikacja, ekran pokazuje `Enable lyrics in Sources`. `[]`: brak tekstu, ekran pokazuje `No synced lyrics`. Inaczej do 6 obiektów `{"t": sekundy, "text": "..."}` rosnąco po `t`; pusty `text` to przerwa instrumentalna. |
| `accent` | RGB565 jako liczba 1–65535 albo `null`. |

`position_s` jest pozycją z chwili wysłania pakietu. Przesunięcie `lyrics_offset_ms` stosuje aplikacja, dodając je do każdego `t` (dodatnie = tekst później). Firmware przyjmuje `t` od -10 do 604800 i pomija błędne wersy bez odrzucania pakietu.

### Ramka USB `SPECTRUM` = 12

Aplikacja → płytka, sekwencja 0, dokładnie 32 bajty (pasmo od najniższego, 0–255). Płytka nigdy na nią nie odpowiada: ani ACK, ani NACK, także przed zalogowaniem i przy złej długości. Aplikacja wysyła ją tylko, gdy `/status` w bieżącej sesji USB ma `audio_spectrum` w `capabilities`. Firmware wygasza widmo po 500 ms bez ramek.

Nowe `capabilities`: `media_lyrics`, `media_accent`, `audio_spectrum`.

### Widok tekstu (320×240, x = 8..311)

| Element | Położenie |
| --- | --- |
| Tytuł nagłówka | `MEDIA // LYRICS` (widok z przyciskami: nadal `MEDIA // CONTROL`) |
| Okładka | `drawArtwork(8, 32, 56)` |
| Tytuł / wykonawca | `(72, 32, w=240, FONT_VALUE)` / `(72, 56, w=240, FONT_BODY, muted)` |
| Postęp | pasek `(72, 80, 160, 5)`, czas `1:12 / 4:21` `(311, 76, FONT_SMALL, TR)` |
| Poprzedni wers | `(8, 92, w=304, FONT_BODY, muted)` |
| Bieżący wers | jedna linia `(8, 124)`, dwie linie `(8, 112)` i `(8, 136)`, `w=304`, `FONT_VALUE`, najwyżej 2 linie, druga z `...` |
| Następny wers | `(8, 162, w=304, FONT_BODY, muted)` |
| Widmo | y = 181..200, 32 słupki szerokości 7 px co 9 px od x = 17 |

### Interfejsy C#

Zaślepki są w `CydStats/Lyrics.cs`, `CydStats/CoverColor.cs` i `CydStats/Spectrum.cs`. Publicznych sygnatur nie zmieniamy bez uzgodnienia; można dodawać nowe.

### Podział plików

| Część | Pliki |
| --- | --- |
| Teksty | `CydStats/Lyrics.cs`, `CydStats.Tests/LyricsTests.cs` |
| Kolor | `CydStats/CoverColor.cs`, `CydStats.Tests/CoverColorTests.cs` |
| Widmo | `CydStats/Spectrum.cs`, `CydStats.Tests/SpectrumTests.cs`, `CydStats/CydStats.csproj` |
| Integracja | `CydStats/{Media,Sender,Transport,Settings,Pages}.cs`, `config/settings.example.json`, pozostałe testy C# |
| Firmware | `src/*` bez `ui_fonts.h`, `tests/firmware/*`, `test_firmware_source.py`, `ci.yml`, `CydStats/Firmware.cs`, `FirmwareTests.cs` |
| Dokumentacja | `README.md`, `DESIGN.md`, `docs/device.md`, lista pomysłów |
