# WG-Frog

[English](README.md) · **Polski**

WG-Frog to klient WireGuard dla Windows, który utrzymuje wiele tuneli VPN jednocześnie. Może je łączyć jeszcze przed zalogowaniem, przez usługę Windows, i sam rozłączać w zaufanych sieciach, na przykład w firmie.

Potrafi też dołączyć do tunelu WireGuard most warstwy 2 (L2) przez VXLAN do routera MikroTik z RouterOS 7. Zdalny komputer działa wtedy tak, jakby był wpięty do sieci lokalnej.

![Główne okno WG-Frog](docs/main-pl.png)

> To wczesna wersja publiczna. Autor używa jej na co dzień, ale nie była szeroko testowana ani niezależnie audytowana. Na czas prób zostaw sobie inną drogę do zdalnych komputerów.

## Co robi

- Prowadzi kilka tuneli WireGuard obok siebie, każdy w osobnym procesie. Zawieszony tunel łączy się od nowa, a reszta działa dalej.
- Importuje tunele z oficjalnej aplikacji WireGuard, z plików .zip albo .conf.
- Pokazuje, czy serwer naprawdę odpowiada, a nie tylko, że karta istnieje.
- Ostrzega, gdy sieci dwóch połączeń się pokrywają, i pomaga to rozwiązać.
- Łączy wybrane tunele przed zalogowaniem do Windows, przez usługę.
- Rozłącza tunel w zaufanych sieciach, na przykład w firmie, a wszędzie indziej łączy.
- Dołącza VXLAN do tunelu i przygotowuje gotowe do wklejenia polecenia dla MikroTika (RouterOS 7): tworzą interfejs VXLAN, dodają go do wybranego mostu (bridge) i przepuszczają go w zaporze. Sam program nic na routerze nie zmienia.
- Szyfruje klucze dla Twojego konta Windows. Hasło główne, PIN i kopia z hasłem są do wyboru.
- Ma polski i angielski interfejs, jasny i ciemny wygląd.

## Instalacja

Pobierz `WG-Frog-Setup-…-x64.exe` z [Releases](https://github.com/zaba44/WG-Frog/releases) i uruchom. WG-Frog pojawi się w menu Start, a usuniesz go w Ustawieniach Windows, jak każdy inny program. Tunele leżą w `%LOCALAPPDATA%\WG-Frog` i zostają po aktualizacji.

Jeśli masz już wersję z pliku .zip, zainstalowany program zaproponuje skopiowanie tuneli ze starego folderu.

**Bez instalowania:** rozpakuj plik .zip do stałego folderu poza `C:\Program Files`, na przykład `C:\Narzedzia\WG-Frog`, i uruchom `WG-Frog.exe`. Folder `driver` musi zostać obok niego. Ta wersja trzyma tunele w tym samym folderze.

Program wymaga uprawnień administratora, bo zakłada karty sieciowe. Nie ma podpisu cyfrowego, więc Windows pokaże „Nieznany wydawca”, a SmartScreen może ostrzec. Sumę kontrolną SHA-256 pliku porównasz z tą na stronie wydania.

Sprawdzona jest tylko wersja 64-bitowa dla procesorów Intel i AMD (x64) w Windows 11. .NET jest w środku.

## Pomoc

Kliknij **Pomoc** w programie albo przeczytaj ją tutaj: [Polski](Help/help.pl.md), [English](Help/help.en.md).

## Pod maską

- **WireGuard (warstwa 3):** oficjalna, podpisana biblioteka `wireguard.dll` (WireGuardNT) projektu WireGuard. Program nie używa Wintun.
- **VXLAN (warstwa 2):** sterownik karty sieciowej TAP-Windows6 od OpenVPN, podpisany przez Microsoft. Pakowaniem i rozpakowywaniem ramek VXLAN zajmuje się sam program. Sterownik jest potrzebny tylko do VXLAN-u.
- **MTU:** dobierane samo, jeśli go nie ustawisz. WireGuard dostaje najwyżej 1420, a VXLAN o 50 mniej niż tunel, zwykle 1370.

Oba składniki są w folderze `driver`, a ich źródła i licencje opisuje [NOTICE.md](NOTICE.md).

## Warto wiedzieć

- Nie ma blokady ruchu poza tunelem: gdy tunel z całym internetem się rozłączy, ruch idzie zwykłą drogą.
- Program z instalatora leży w chronionym folderze. Wersja z pliku .zip działa z prawami administratora z folderu, do którego ją rozpakujesz. Każdy program, który może zmieniać w nim pliki, także inny program na Twoim koncie, mógłby przejąć te prawa. Nie trzymaj go w folderze wspólnym. Przy ręcznym uruchomieniu Windows pyta o zgodę. Usługa i start po zalogowaniu, które działają bez pytania, używają kopii z folderu chronionego.
- Program nie wysyła żadnych statystyk. Raz dziennie pyta GitHuba o listę wydań, żeby dać znać o nowej wersji. Nie wysyła niczego o Tobie ani o tunelach i niczego nie pobiera; GitHub widzi tylko Twój adres IP, jak przy każdych odwiedzinach. Możesz to wyłączyć w ustawieniach.
- Dziennik i lista nazw tuneli są otwartym tekstem. Zanim dołączysz dziennik do zgłoszenia, usuń z niego prywatne nazwy i adresy.
- Problemy z bezpieczeństwem zgłaszaj prywatnie przez **Security → Report a vulnerability** na GitHubie, a nie w publicznym zgłoszeniu.

## Co dalej

Bez dat, tylko kolejność, w jakiej planuję pracować.

**Najpierw**

- VXLAN bezpośrednio między dwoma komputerami
- „Którędy pójdzie ruch?”: wpisujesz adres i widzisz, który tunel go obsłuży
- „Dlaczego nie działa?”: program sprawdza tunel i mówi, co jest nie tak

**Potem**

- tryb serwera WireGuard, z kodem QR dla telefonów
- dwa komputery w jednej sieci lokalnej bez MikroTika

**Później**

- blokada ruchu poza tunelem (kill switch) jako opcja przy tunelu
- grupy tuneli
- dostęp do całej sieci lokalnej za serwerem

Czegoś brakuje? [Zgłoś to](https://github.com/zaba44/WG-Frog/issues) i napisz, do czego byłoby Ci potrzebne.

## Budowanie

Potrzebny jest .NET 10 SDK w Windows. Uruchom `build.bat` albo użyj poleceń z [README.md](README.md#build).

## Licencja

[GPL v3](LICENSE) z warunkami dodatkowymi w [NOTICE.md](NOTICE.md): zostaje nazwisko autora i link do oryginału, przerobione wersje są oznaczone jako zmienione i nie używają nazwy WG-Frog, logo ani żaby. Dołączone składniki mają własne licencje, wymienione w tym samym pliku.

Jeśli program Ci się przydaje, możesz [wesprzeć autora](https://cuplink.to/zaba44).

„WireGuard” to zastrzeżony znak towarowy Jasona A. Donenfelda. To nie jest oficjalny program projektu WireGuard.
