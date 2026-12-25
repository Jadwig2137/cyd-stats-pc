# Pomysły na nowe funkcje

Propozycje do wyboru. Wybrane dostaną osobny projekt i plan. Nakład to przybliżona wielkość zmiany: **S** jeden moduł, **M** kilka modułów, **L** aplikacja, firmware i protokół.

## Polecane na początek

### 1. Karty AMD i Intel bez dodatkowych programów (M)
Bez karty NVIDIA kafelek GPU jest dziś pusty, jeśli nie działa zewnętrzny monitor. Wbudowana biblioteka LibreHardwareMonitor obsługuje GPU, ale aplikacja włącza w niej tylko CPU.
- **Zmiana:** kolejność źródeł NVML → wbudowany odczyt GPU → zewnętrzny HTTP/WMI. Firmware bez zmian.
- **Do sprawdzenia:** które odczyty działają bez uprawnień administratora; potrzebny komputer z taką kartą.

### 2. Powiadomienia Windows o alertach (S)
Progi CPU, GPU, temperatury i pamięci już istnieją, ale widać je tylko na CYD.
- **Zmiana:** powiadomienie z zasobnika, gdy próg jest przekroczony przez np. 30 s, z przerwą między powtórzeniami. Przełącznik w Preferences. Firmware bez zmian.

### 3. Automatyczny układ ekranu głównego (M)
Ekran sam wybiera widok: **Performance** przy dużym obciążeniu GPU, **Media** podczas odtwarzania, w pozostałych przypadkach **Balanced**.
- **Zmiana:** opcja `AUTO` w firmware, z opóźnieniem, żeby widok nie skakał.
- **Ryzyko:** obecna aplikacja odrzuci nieznaną wartość układu, więc `AUTO` musi być osobnym polem, nie nową wartością `layout`.

## Dalsze pomysły

| Funkcja | Co daje | Nakład | Uwagi |
| --- | --- | --- | --- |
| Start/stop nadajnika z menu w zasobniku | sterowanie bez otwierania okna | S | tylko aplikacja |
| Min./maks. sesji na stronie Trends | najwyższa temperatura i obciążenie od startu | S | tylko firmware |
| Szyfrowanie haseł i tokenów (DPAPI) | sekrety nie leżą jawnym tekstem | M | plik nie da się przenieść na inne konto Windows; potrzebna migracja |
| Kalibracja dotyku | celny dotyk na egzemplarzach z innym panelem | M | dziś zakres 300–3800 jest wpisany na stałe |
| Timer skupienia (Pomodoro) na ekranie | odliczanie bez telefonu | M | tylko firmware; potrzebne miejsce w interfejsie |
| Strona skrótów | przyciski uruchamiające wybrane akcje na PC | L | tylko lista akcji ustawiona w aplikacji, nigdy dowolne polecenia z sieci |
| Kilka ekranów CYD naraz | np. statystyki na jednym, media na drugim | L | jedna sesja i ustawienia na każde urządzenie |

## Rekomendacja
Najpierw poprawki z planu stabilności, potem 2 → 1 → 3. Powiadomienia są najmniejsze i wykorzystują gotowe progi. Obsługa AMD/Intel pomoże największej grupie osób, ale wymaga testów na sprzęcie.
