# Stabilność CYD Stats – plan wdrożenia

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Nadajnik i ekran same wracają do pracy po błędach, które dziś zatrzymują je na stałe, a CI pilnuje, żeby tak zostało.

**Architecture:** Każda poprawka wydziela małą, testowalną decyzję (typ wyjątku, licznik ponowień, bramka dotyku) z kodu zależnego od Windows lub ESP32. Protokół 2 i format ustawień się nie zmieniają. CI powstaje pierwsze, bo testy C# działają tylko na Windows.

**Tech Stack:** .NET 10 / WPF / xUnit, Arduino-ESP32 2.0.17 (PlatformIO), Python `unittest`, GitHub Actions.

**Spec:** Osobnej specyfikacji nie ma. Wymaganiem jest tabela „Problemy” poniżej, z przeglądu kodu z 2026-12-25 (commit `849481f`).

| # | Problem | Zadanie |
| --- | --- | --- |
| 1 | Po restarcie ESP32 przy otwartym COM każda ramka dostaje NACK `unauthorized`; port nigdy nie jest otwierany ponownie | 2 |
| 2 | Wyjątek z `hw.Poll` kończy nadajnik na stałe | 3 |
| 3 | Odrzucona okładka jest wysyłana co sekundę i wygląda jak awaria urządzenia | 4 |
| 4 | Zapis po nieudanym odczycie ustawień kasuje tokeny i hasło Wi-Fi | 5 |
| 5 | Przytrzymanie palca powtarza akcję co 180 ms | 6 |
| 6 | Firmware bez tokena uruchamia OTA bez hasła | 7 |
| 7 | Brak CI; `TFT_eSPI` bez wersji | 1 |

## Global Constraints

- Protokół pozostaje w wersji 2; stary klient i stary firmware muszą dalej współpracować z nowymi.
- `platform = espressif32@7.0.1` bez zmian; `src/ui_fonts.h` bez zmian.
- W `main.ino` dokładnie jedno `tft.fillScreen(`.
- `usb_only` nigdy nie wysyła telemetrii przez HTTP.
- Interfejs aplikacji, logi i dokumentacja w repozytorium są po angielsku.
- Tokenów i haseł nie wolno wypisywać w logach.
- Testy C# wymagają Windows. Na Linuksie działa tylko `dotnet build CydStats.slnx -c Release -p:EnableWindowsTargeting=true`; wynik testów daje wtedy CI.

## Review Focus

1. **Zły token po restarcie płytki:** użytkownik widzi `unauthorized`, a `usb_preferred` przechodzi na Wi-Fi zamiast stać w miejscu (zadanie 2).
2. **Restart płytki w trakcie wysyłania okładki:** port zostaje zamknięty i następna telemetria go otwiera (zadanie 2).
3. **Zmiana utworu w czasie przerwy po odrzuconej okładce:** nowa okładka idzie od razu (zadanie 4).
4. **Plik ustawień zablokowany lub nieobecny podczas robienia kopii:** aplikacja i tak startuje (zadanie 5).
5. **Drganie linii IRQ i przepełnienie `millis()`:** jedno dotknięcie to nadal jedna akcja (zadanie 6).

## Pliki

| Plik | Rola |
| --- | --- |
| `.github/workflows/ci.yml` (nowy) | testy C#, testy Pythona, test bramki dotyku, build firmware |
| `CydStats/ArtworkRetry.cs` (nowy) | decyzja, kiedy ponowić okładkę |
| `src/touch_gate.h` (nowy) | „jedno dotknięcie = jedna akcja”, bez zależności od Arduino |
| `tests/firmware/touch_gate_test.cpp` (nowy) | test bramki na komputerze |
| `CydStats/{Transport,Hardware,Sender,Settings,Firmware}.cs`, `CydStats/MainWindow.xaml.cs` | poprawki |
| `src/main.ino`, `platformio.ini` | dotyk, OTA, wersja, przypięcie biblioteki |

---

### Task 1: CI i przypięcie `TFT_eSPI`

**Files:**
- Create: `.github/workflows/ci.yml`
- Modify: `platformio.ini`
- Test: `legacy/python/tests/test_platformio_config.py`

**Interfaces:**
- Produces: job `python` na `ubuntu-latest`, do którego zadanie 6 dopisuje krok.

- [ ] **Step 1: Dopisz test** w `PlatformIoConfigTests`

```python
def test_tft_library_is_pinned(self):
    config = (ROOT / "platformio.ini").read_text(encoding="utf-8")
    self.assertIn("bodmer/TFT_eSPI @ 2.5.43", config)
```

- [ ] **Step 2: Sprawdź, że nie przechodzi.** Z `legacy/python`: `PYTHONPATH=../.. python -m unittest tests.test_platformio_config -v`. Oczekiwane: FAIL.
- [ ] **Step 3: W `platformio.ini`** zamień `TFT_eSPI` w `lib_deps` na `bodmer/TFT_eSPI @ 2.5.43` (wersja z `docs/verification.md`).
- [ ] **Step 4: Powtórz polecenie z kroku 2.** Oczekiwane: PASS.
- [ ] **Step 5: Utwórz `ci.yml`** uruchamiany na `push` i `pull_request`, z `permissions: contents: read` i trzema niezależnymi jobami:

| Job | System | Polecenia |
| --- | --- | --- |
| `desktop` | `windows-latest`, .NET `10.0.x` | `dotnet test CydStats.slnx -c Release` |
| `python` | `ubuntu-latest`, Python `3.12` | `pip install "pillow==12.0.0" pykakasi`, potem z `legacy/python` z `PYTHONPATH=../..`: `python -m unittest discover -s tests -p "test_*.py" -v` |
| `firmware` | `ubuntu-latest`, Python `3.12` | `pip install platformio`, `pio run -e cyd-2432s028`; cache `~/.platformio` z kluczem od hasha `platformio.ini` |

Pillow musi być przypięte: z 12.0.0 przechodzi 99 testów, a w wersji 13 testy fontów zgłosiły w środowisku przeglądu błąd `raqm_layout() failed`.

- [ ] **Step 6: Commit i push**, potem sprawdź przebieg w GitHub Actions. Oczekiwane: trzy zielone joby. Jeśli `desktop` nie przejdzie na serwerowym Windows, najpierw ustal przyczynę; nie pomijaj testów.

```bash
git add .github platformio.ini legacy/python/tests/test_platformio_config.py
git commit -m "Add CI and pin TFT_eSPI"
```

---

### Task 2: Ponowne logowanie USB po restarcie płytki

**Files:**
- Modify: `CydStats/Transport.cs`
- Test: `CydStats.Tests/TransportTests.cs`

**Interfaces:**
- Produces: `public sealed class DeviceSessionLostException(string message) : IOException(message)` oraz `public static Exception Rejection(Op type, string reason)` w publicznej klasie `Transport`.

- [ ] **Step 1: Napisz testy.** `RebootedBoard : IUsb` ma `bool Authenticated = true`; gdy jest `false`, `Request` rzuca `Transport.Rejection(type, "unauthorized")`.

```csharp
[Theory]
[InlineData(Op.Telemetry)]
[InlineData(Op.Artwork)]
public async Task BoardRestartReopensUsbSession(Op interrupted)
{
    var s = new Settings();
    s.Connection.Mode = "usb_only";
    var boards = new List<RebootedBoard>();
    using var link = new Transport(s, _ => { }, factory: _ => { boards.Add(new()); return boards[^1]; });
    await link.Send(Op.Telemetry, [], default);
    boards[0].Authenticated = false;
    await Assert.ThrowsAsync<DeviceSessionLostException>(() => link.Send(interrupted, [], default));
    await link.Send(Op.Telemetry, [], default);
    Assert.Equal(2, boards.Count);
}

[Fact]
public void OnlyLostSessionsCloseThePort()
{
    Assert.IsType<DeviceSessionLostException>(Transport.Rejection(Op.Telemetry, "unauthorized"));
    Assert.IsType<InvalidDataException>(Transport.Rejection(Op.Artwork, "invalid artwork"));
    Assert.Contains("unauthorized", Transport.Rejection(Op.Hello, "unauthorized").Message);
}
```

Dodaj też `RestartFallsBackToWifiWhenTokenIsWrong`: tryb `usb_preferred`, istniejący stub `Http`; pierwsza fabryka daje `RebootedBoard`, kolejne rzucają `IOException("CYD rejected Hello: unauthorized")`. Po ustawieniu `Authenticated = false` jedno `Send(Op.Telemetry, …)` ma się udać, a `Http.Calls` ma mieć dokładnie jeden wpis.

- [ ] **Step 2: Uruchom** `dotnet test CydStats.slnx -c Release --filter TransportTests`. Oczekiwane: błąd kompilacji, brak `DeviceSessionLostException`.
- [ ] **Step 3: Zaimplementuj `Rejection`** i użyj go w `Usb.Request` dla `Op.Nack`. Komunikat bez zmian: `CYD rejected {type}: {reason}`. Nowy typ dziedziczy po `IOException`, więc istniejący filtr `catch` w `Transport.Send` zamknie port. Pozostałe NACK-i to nadal `InvalidDataException` i portu nie zamykają.
- [ ] **Step 4: Powtórz polecenie z kroku 2.** Oczekiwane: PASS.
- [ ] **Step 5: Commit** `Reconnect USB after the board restarts`.

---

### Task 3: Błąd czujnika nie zatrzymuje nadajnika

**Files:**
- Modify: `CydStats/Hardware.cs`, `CydStats/Sender.cs`, `CydStats/MainWindow.xaml.cs` (`MonitorLocal`)
- Test: `CydStats.Tests/TelemetryTests.cs`

**Interfaces:**
- Produces: `Sample.Empty` (`public static readonly`, wszystkie odczyty `null`) oraz `public static Sample Hardware.PollSafely(Func<Sample> poll, ref string? lastError, Action<string> log)`.

- [ ] **Step 1: Napisz test**

```csharp
[Fact]
public void SensorFailureYieldsEmptySampleAndLogsOnce()
{
    var log = new List<string>();
    string? last = null;
    Sample Fail() => throw new System.ComponentModel.Win32Exception(5);
    Assert.Equal(Sample.Empty, Hardware.PollSafely(Fail, ref last, log.Add));
    Assert.Equal(Sample.Empty, Hardware.PollSafely(Fail, ref last, log.Add));
    Assert.StartsWith("Local sensors: ", Assert.Single(log));
    var good = Sample.Empty with { Gpu = new(15) };
    Assert.Equal(good, Hardware.PollSafely(() => good, ref last, log.Add));
    Hardware.PollSafely(Fail, ref last, log.Add);
    Assert.Equal(2, log.Count);
}
```

- [ ] **Step 2: Uruchom** `dotnet test CydStats.slnx -c Release --filter TelemetryTests`. Oczekiwane: błąd kompilacji.
- [ ] **Step 3: Zaimplementuj `PollSafely`.** Łapie każdy `Exception`, loguje tylko zmianę komunikatu, a udany odczyt zeruje `lastError`.
- [ ] **Step 4: Rozszerz filtr w `Hardware.Rate`** o `Win32Exception` i `UnauthorizedAccessException`, żeby błąd dysku nie kasował pozostałych odczytów.
- [ ] **Step 5: Użyj `PollSafely`** w pętli `Sender.Run` i w `MainWindow.MonitorLocal`, każde z własną zmienną `lastError`.
- [ ] **Step 6: Powtórz polecenie z kroku 2.** Oczekiwane: PASS.
- [ ] **Step 7: Commit** `Keep sending when a local sensor fails`.

---

### Task 4: Przerwy między próbami wysłania okładki

**Files:**
- Create: `CydStats/ArtworkRetry.cs`
- Modify: `CydStats/Sender.cs`
- Test: `CydStats.Tests/ArtworkRetryTests.cs`

**Interfaces:**
- Produces: `public sealed class ArtworkRetry` z metodami `bool Ready(string id, long now)`, `void Failed(string id, long now)`, `void Succeeded()`. Czas w ms, jak `Environment.TickCount64`.

- [ ] **Step 1: Napisz test**

```csharp
[Fact]
public void BacksOffPerCoverAndResetsForNewTrack()
{
    var retry = new ArtworkRetry();
    Assert.True(retry.Ready("a", 0));
    retry.Failed("a", 0);
    Assert.False(retry.Ready("a", 4999));
    Assert.True(retry.Ready("a", 5000));
    retry.Failed("a", 5000);
    Assert.False(retry.Ready("a", 14999));
    Assert.True(retry.Ready("a", 15000));
    Assert.True(retry.Ready("b", 5001));
    long now = 15000;
    for (int i = 0; i < 10; i++) retry.Failed("a", now);
    Assert.False(retry.Ready("a", now + 59999));
    Assert.True(retry.Ready("a", now + 60000));
    retry.Succeeded();
    Assert.True(retry.Ready("a", now));
}
```

- [ ] **Step 2: Uruchom** `dotnet test CydStats.slnx -c Release --filter ArtworkRetryTests`. Oczekiwane: błąd kompilacji.
- [ ] **Step 3: Zaimplementuj klasę.** Pierwsza przerwa 5 s, potem podwajanie do 60 s. `Failed` z innym `id` zaczyna od 5 s.
- [ ] **Step 4: W `Sender.Run`** przenieś sprawdzenie `cached_artwork_id` i `Op.Artwork` do osobnego `try` po udanej telemetrii, wykonywanego tylko przy `Ready`. Błąd wywołuje `Failed` i loguje `Artwork: {message}`, ale nie ustawia `Live.Error`. Anulowanie nadajnika nadal przerywa pętlę. Po udanej wysyłce wywołaj `Succeeded`.
- [ ] **Step 5: Uruchom całość:** `dotnet test CydStats.slnx -c Release`. Oczekiwane: PASS.
- [ ] **Step 6: Commit** `Back off after rejected artwork`.

---

### Task 5: Kopia nieczytelnych ustawień

**Files:**
- Modify: `CydStats/Settings.cs` (`Store`), `CydStats/MainWindow.xaml.cs` (konstruktor)
- Test: `CydStats.Tests/SettingsTests.cs`

**Interfaces:**
- Produces: `public static string? Store.PreserveInvalid(string path)`; zwraca ścieżkę kopii albo `null`, gdy pliku nie ma lub nie da się go skopiować.

- [ ] **Step 1: Napisz test** `UnreadableSettingsArePreservedOnce` w katalogu tymczasowym. Asercje:
  - dla pliku `settings.json` z treścią `{broken` kopia nazywa się `settings.invalid-<8 znaków hex>.json` i ma tę samą treść;
  - drugie wywołanie zwraca tę samą ścieżkę, a w katalogu nadal są dwa pliki;
  - inna uszkodzona treść tworzy trzeci plik;
  - nieistniejący plik daje `null`;
  - plik otwarty z `FileShare.None` daje `null`, bez wyjątku.
- [ ] **Step 2: Uruchom** `dotnet test CydStats.slnx -c Release --filter SettingsTests`. Oczekiwane: błąd kompilacji.
- [ ] **Step 3: Zaimplementuj.** Znaki hex to początek SHA-256 treści. Oryginał zostaje na miejscu. Łapane są tylko `IOException` i `UnauthorizedAccessException`.
- [ ] **Step 4: Wywołaj w `catch`** odczytu ustawień dla `Store.FileName`. Gdy kopia powstała, zaloguj: `Settings unavailable: {message} A copy was kept as {file name}.`
- [ ] **Step 5: Powtórz polecenie z kroku 2.** Oczekiwane: PASS.
- [ ] **Step 6: Dopisz w README** („Storage and firmware”), że kopie `settings.invalid-*.json` też zawierają hasła i tokeny.
- [ ] **Step 7: Commit** `Preserve unreadable settings before they can be overwritten`.

---

### Task 6: Jedno dotknięcie = jedna akcja

**Files:**
- Create: `src/touch_gate.h`, `tests/firmware/touch_gate_test.cpp`
- Modify: `src/main.ino` (`checkTouch`), `CydStats/Firmware.cs` (`Stage`), `.github/workflows/ci.yml`, `DESIGN.md`
- Test: `CydStats.Tests/FirmwareTests.cs`

**Interfaces:**
- Consumes: job `python` z zadania 1.
- Produces: `class TouchGate { public: bool ready(bool down, uint32_t now); void accept(); };`, tylko `<stdint.h>`.

- [ ] **Step 1: Napisz `touch_gate_test.cpp`** z makrem sprawdzającym, które kończy program kodem 1 (nie `assert`, bo znika z `NDEBUG`). Przypadki:
  - pierwsze `ready(true, 0)` to `true`; bez `accept()` kolejne też `true`, bo błędny odczyt współrzędnych nie zużywa dotknięcia;
  - po `accept()` trzymanie palca do 5000 ms zawsze daje `false`;
  - puszczenie na 59 ms nie odblokowuje, na 60 ms odblokowuje;
  - przerwa 20 ms w trakcie trzymania (drganie IRQ) nie odblokowuje;
  - puszczenie od `now = 0xFFFFFFE0` do `0x0000001C` (60 ms przez przepełnienie) odblokowuje.
- [ ] **Step 2: Uruchom.** Oczekiwane: błąd kompilacji, brak `touch_gate.h`.

```bash
mkdir -p build && g++ -std=c++17 -Wall -Werror -Isrc tests/firmware/touch_gate_test.cpp -o build/touch_gate_test && ./build/touch_gate_test
```

- [ ] **Step 3: Zaimplementuj `TouchGate`** i powtórz krok 2. Oczekiwane: kod wyjścia 0.
- [ ] **Step 4: Podłącz w `checkTouch`.** `ready(digitalRead(TOUCH_IRQ_PIN) == LOW, millis())` zastępuje warunek 180 ms i musi być wołane w każdym przebiegu, także bez dotyku. `accept()` wywołaj po sprawdzeniu zakresu współrzędnych, razem z `lastTouchMillis`. Dotyk budzący ekran też jest zużywany.
- [ ] **Step 5: Dodaj `touch_gate.h` do listy plików w `Firmware.Stage`** i do listy w `StagingNeverOverwritesPythonHeader`, z asercją, że plik jest w `out/src`. Bez tego kompilacja firmware z aplikacji przestanie działać.
- [ ] **Step 6: Dopisz krok 2 do joba `python`** w CI, a w `DESIGN.md` §2.1 zamień „`180 ms` debounce” na „one action per touch, `60 ms` release debounce”.
- [ ] **Step 7: Sprawdź:** `pio run -e cyd-2432s028` (SUCCESS), testy Pythona i `dotnet test CydStats.slnx -c Release --filter FirmwareTests` (PASS).
- [ ] **Step 8: Commit** `Trigger one action per touch`.

Świadoma zmiana: przytrzymanie nie przewija już godzin snu. Każde 30 minut to jedno dotknięcie.

---

### Task 7: OTA tylko z hasłem, wersja 3.0.1 i odbiór na sprzęcie

**Files:**
- Modify: `src/main.ino` (`setupOTA`, `heapText`, `FIRMWARE_VERSION`), `CydStats/CydStats.csproj`, `docs/device.md`, `docs/verification.md`
- Test: `legacy/python/tests/test_firmware_source.py`

- [ ] **Step 1: Zmień testy.** W `test_firmware_version_is_single_source` oczekuj `3.0.1`. Dodaj:

```python
def test_ota_is_never_open_without_token(self):
    setup = self.source.split("void setupOTA() {", 1)[1].split("\n}", 1)[0]
    self.assertNotIn("ElegantOTA.begin(&server);", setup)
    self.assertIn("esp_random()", setup)
    self.assertEqual(setup.count("ArduinoOTA.setPassword("), 2)
```

- [ ] **Step 2: Uruchom** z `legacy/python`: `PYTHONPATH=../.. python -m unittest tests.test_firmware_source -v`. Oczekiwane: 2 × FAIL.
- [ ] **Step 3: Zmień `setupOTA`.** Bez tokena nie uruchamiaj ElegantOTA, a ArduinoOTA daj losowe hasło z czterech `esp_random()` (32 znaki hex), nigdzie niewypisywane. Samego `ArduinoOTA.begin()` nie usuwaj, bo odpowiada za mDNS. `heapText()` ma pokazywać `OTA OFF` także przy pustym tokenie.
- [ ] **Step 4: Ustaw wersję `3.0.1`** w `FIRMWARE_VERSION` i w `CydStats.csproj`.
- [ ] **Step 5: Powtórz krok 2 i `pio run -e cyd-2432s028`.** Oczekiwane: PASS i SUCCESS.
- [ ] **Step 6: Odbiór na płytce (wykonuje właściciel sprzętu).** Wyniki zapisz w `docs/verification.md`; niewykonane punkty oznacz jako `pending`:
  - podczas wysyłania przez USB naciśnij RESET na CYD; dane wracają bez klikania, w `usb_only` i w `usb_preferred`;
  - przytrzymaj Play/Pause przez 2 s; stan zmienia się raz;
  - przytrzymaj wiersz ustawień przez 2 s; wartość zmienia się raz;
  - szybkie pojedyncze dotknięcia na każdej stronie są wykrywane;
  - OTA z poprawnym tokenem działa.
- [ ] **Step 7: Commit** `Require a password for OTA and release 3.0.1`.
