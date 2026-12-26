# Pomysły na nowe funkcje

Lista na okres po v5 (wtyczkach). Same wtyczki są już w aplikacji, więc nie ma ich na tej liście. Propozycje do wyboru, wybrane dostaną osobny projekt i plan. Nakład to przybliżona wielkość zmiany: **S** jeden moduł, **M** kilka modułów, **L** aplikacja, firmware i protokół.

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
| Sklep z wtyczkami | lista sprawdzonych wtyczek do instalacji z aplikacji | L | publiczne repozytorium z przejrzaną listą i sumami kontrolnymi plików; najpierw ograniczyć uprawnienia procesu wtyczek w Windows i ponownie ocenić zabezpieczenia |
| Min./maks. sesji | najwyższa temperatura i obciążenie od startu | S | strona Trends już nie istnieje, więc jako wtyczka |
| Sceny: miasto, lot, czarna dziura | animowany ekran zamiast liczb | L | wtyczki nie mają obrazów ani animacji, więc tylko w firmware; przy `reduced_motion` bez ruchu |
| Mikser głośności | głośność programów z ekranu | L | wtyczki nie obsługują dotyku; potrzebne miejsce w interfejsie |
| Japońskie teksty jako obrazy | oryginalny zapis zamiast romaji | L | czcionka ekranu ma tylko litery łacińskie; sprawdzić pamięć i czas przesyłania |
| Historia słuchania | co i jak długo było odtwarzane | M | zapis tylko na PC, domyślnie wyłączony |
| Szyfrowanie haseł i tokenów (DPAPI) | sekrety nie leżą jawnym tekstem | M | plik nie da się przenieść na inne konto Windows; potrzebna migracja |
| Kalibracja dotyku | celny dotyk na egzemplarzach z innym panelem | M | dziś zakres 300–3800 jest wpisany na stałe |
| Timer skupienia (Pomodoro) na ekranie | odliczanie bez telefonu | M | tylko firmware; potrzebne miejsce w interfejsie |
| Strona skrótów | przyciski uruchamiające wybrane akcje na PC | L | tylko lista akcji ustawiona w aplikacji, nigdy dowolne polecenia z sieci |
| Kilka ekranów CYD naraz | np. statystyki na jednym, media na drugim | L | jedna sesja i ustawienia na każde urządzenie |
| Tryb gry (FPS) | liczba klatek i obciążenie podczas gry | L | aplikacja nie odczytuje dziś FPS; trzeba wybrać źródło i sprawdzić jego uprawnienia |
| Pilot do pokoju (IR) | sterowanie urządzeniami na podczerwień z ekranu | M | firmware ma już kody i endpointy `/ir/*`; brakuje przycisków na ekranie |
| Maskotka | postać reagująca na stan komputera | M | tylko firmware; przy `reduced_motion` bez ruchu |
| Próg alertu temperatury CPU | ostrzeżenie o przegrzaniu procesora | L | dziś próg temperatury ma tylko GPU; nowe pole w `alert_thresholds` |
| Oryginalne tytuły japońskich utworów | teksty także wtedy, gdy odtwarzacz podaje tytuł w romaji | M | gdy LRCLIB nic nie znajdzie, zapytać japoński katalog Apple o oryginalny zapis i szukać ponownie; tytuł i wykonawca trafiają wtedy też do Apple, więc osobna opcja, domyślnie wyłączona; najpierw sprawdzić, czy katalog znajduje takie utwory |

## Rekomendacja
Po wydaniu v5: 2 → 1 → 3. Powiadomienia są najmniejsze i wykorzystują gotowe progi. Obsługa AMD/Intel pomoże największej grupie osób, ale wymaga testów na sprzęcie.
