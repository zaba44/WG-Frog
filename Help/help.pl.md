# WG-Frog: pomoc

[English](help.en.md)

WG-Frog łączy komputer z serwerami WireGuard. Może trzymać kilka tuneli naraz i do jednego z nich dołączyć VXLAN. Aplikacja WireGuard nie jest mu potrzebna, ale może działać obok.

## Pierwsze kroki

Kliknij **Dodaj** i wklej konfigurację WireGuard albo wczytaj ją z pliku .conf. Potem kliknij **Połącz**.

### Tunele z aplikacji WireGuard

1. W aplikacji WireGuard kliknij strzałkę obok „Dodaj tunel” i wybierz eksport wszystkich tuneli do pliku .zip.
2. W WG-Frog kliknij **Import…**, **Wybierz plik…** i wskaż ten plik.
3. Zaznacz tunele do dodania i kliknij **Importuj**.
4. Usuń plik z eksportu, bo zawiera klucze bez szyfrowania.

Ten sam tunel włączaj tylko w jednym programie i na jednym komputerze naraz. Dwa z tym samym kluczem rozłączają się nawzajem.

### Nowa wersja programu

Gdy wyjdzie nowa wersja, program pokaże powiadomienie i przycisk **Nowa wersja** nad listą. Otwiera on stronę wydań na GitHubie z opisem zmian i plikiem do pobrania. Program sprawdza to raz dziennie i sam niczego nie pobiera. Możesz to wyłączyć w ustawieniach.

**Program z instalatora:** kliknij **Zakończ** i uruchom nowy instalator. Tunele i ustawienia zostają, a usługa i kopia uruchamiana po zalogowaniu odświeżą się same, gdy program się włączy.

**Program z pliku .zip:** kliknij **Zakończ**, podmień plik WG-Frog.exe w folderze programu i uruchom go. Tunele i ustawienia zostają, a kopia uruchamiana po zalogowaniu odświeża się sama. Folder `driver` musi leżeć obok programu. Do wersji 0.8.3 nazywał się `sterownik` i ten też działa, więc wystarczy podmienić sam plik exe.

Folder `C:\Program Files\WG-Frog` należy do usługi. Jeśli masz tam rozpakowany program, po uruchomieniu zaproponuje on skopiowanie siebie razem z tunelami do `%LOCALAPPDATA%\Programs\WG-Frog` i zrobi skrót na pulpicie. Stary folder zostaje bez zmian. Kolejne wersje wgrywaj już do nowego: kliknij skrót prawym przyciskiem i wybierz **Otwórz lokalizację pliku**.

### Z pliku .zip na instalator

1. W dotychczasowym programie kliknij **Zakończ**.
2. Uruchom instalator, a potem WG-Frog z menu Start.
3. Program znajdzie stary folder i zapyta, czy skopiować tunele. Jeśli go nie znajdzie, kliknij na pustej liście **Tunele z wersji zip…** i wskaż folder z dotychczasowym WG-Frog.exe.

Stary folder zostaje bez zmian jako kopia zapasowa. Od tej pory włączaj już tylko zainstalowany program, bo zmian z jednego nie widać w drugim. Gdy wszystko działa, stary folder możesz usunąć.

### Odinstalowanie

Usuń WG-Frog w Ustawieniach Windows: **Aplikacje**, **Zainstalowane aplikacje**. Zniknie też usługa, start po zalogowaniu, karta FrogVXLAN i reguły zapory. O tunele program zapyta i zostawi je, jeśli nie każesz ich usunąć.

## Lista i stany

- **Połączony**: serwer odpowiedział w ciągu ostatnich 3 minut.
- **Łączę…**: karta jest gotowa, program czeka na pierwszą odpowiedź.
- **Bezczynny**: nic nie płynie, więc nie wiadomo, czy serwer odpowiada. Okaże się to przy pierwszym ruchu.
- **Serwer nie odpowiada**: dane wychodzą, a od ponad 20 sekund nic nie wraca. Sprawdź internet, adres serwera i klucze. Program co chwilę próbuje obudzić serwer i sam zauważy jego powrót. Gdy tunel ma kilka serwerów, zobaczysz, który milczy. Serwer, którego nazwy nie da się odczytać, nie blokuje pozostałych: program dołączy go sam, gdy nazwa zacznie działać. Wyjątkiem jest serwer, przez który ma iść cały internet albo DNS tego komputera. Bez jego adresu tunel się nie włączy.
- **Sieci się pokrywają**: tunel działa, ale te same adresy ma też inne połączenie. Pomoże przycisk **Rozwiąż**.
- **Zawiesił się, łączę ponownie**: program sam kończy ten tunel i łączy go od nowa.

Włączone tunele są na górze listy. Kliknięcie w pasek pod nagłówkiem zostawia na liście tylko włączone. Gwiazdka dodaje tunel do ulubionych.

Prawy przycisk myszy na tunelu otwiera menu: połączenie, zmiana, zapis do pliku .conf, kopiowanie konfiguracji i usunięcie.

## Ikona i start

Krzyżyk chowa okno do ikony przy zegarze, a tunele działają dalej. Lewy przycisk myszy na ikonie otwiera okno, prawy pokazuje tunele z przełącznikami. Program zamyka przycisk **Zakończ**.

Kolorowa ikona znaczy, że jakiś tunel pracuje, szara, że żaden, a wykrzyknik to problem. Windows 11 chowa nowe ikony pod strzałką ^ obok zegara. Możesz ją stamtąd przeciągnąć na pasek.

### Łączenie po zalogowaniu

W **Ustawieniach** włącz **Uruchamiaj po zalogowaniu do Windows**, a przy tunelu zaznacz **Łącz przy starcie**. Jeśli przeniesiesz folder programu, uruchom go raz z nowego miejsca.

Windows uruchamia wtedy program bez pytania o zgodę, dlatego startuje chroniona kopia z `C:\Program Files\WG-Frog-okno`, której inne programy nie mogą podmienić. Tunele, ustawienia i dziennik zostają tam, gdzie były. Po wyłączeniu tej opcji kopia znika, najpóźniej gdy następnym razem sam uruchomisz program z jego folderu. W wersji z pliku .zip zrób to, zanim skasujesz folder. Odinstalowanie zrobi to za Ciebie.

## Przed zalogowaniem

Zaznacz przy tunelu **Przed zalogowaniem**. Program założy usługę Windows, która łączy ten tunel zaraz po starcie komputera. Tunel działa też po wylogowaniu i po zamknięciu okna.

- Ręczne rozłączenie trwa do wylogowania albo restartu Windows. Potem usługa łączy tunel znowu.
- Bez internetu usługa próbuje dalej, co 20 sekund i po każdej zmianie sieci.
- Kopię klucza takiego tunelu odczyta sam komputer, bez Twojego hasła i PIN-u. Dostęp do niej mają tylko administratorzy.
- Przy **Zakończ** wybierasz, czy zamknąć tylko program, czy zatrzymać też usługę. Zatrzymana rusza znowu z programem albo z komputerem.
- Po podmianie WG-Frog.exe usługa zaktualizuje się sama przy pierwszym uruchomieniu programu. Jej tunele rozłączą się wtedy na kilka sekund.
- Usługa znika po odznaczeniu ostatniego tunelu albo po kliknięciu **Usuń usługę…** w Ustawieniach. W wersji z pliku .zip zrób to, zanim skasujesz folder programu. Odinstalowanie zrobi to za Ciebie.

## Zaufane sieci

W firmie tunel do firmy jest zbędny. Program może go tam sam rozłączać, a wszędzie indziej łączyć.

1. Będąc na miejscu, zaznacz przy tunelu **Łącz przy starcie** albo **Przed zalogowaniem** i kliknij **Zaufane sieci…**.
2. Wpisz nazwę, kliknij **Zapamiętaj tę sieć**, a potem **Zapisz**.

- Sieć jest rozpoznawana po numerze MAC i adresie routera, tak samo po kablu i po Wi-Fi. Po wymianie routera zapamiętaj ją od nowa.
- Rozpoznawanie po samej nazwie Wi-Fi to dodatek. Nowszy Windows podaje ją tylko z włączoną Lokalizacją.
- Ręczne połączenie albo rozłączenie obowiązuje do wejścia do zaufanej sieci albo wyjścia z niej.
- MAC routera i nazwę Wi-Fi da się podrobić. Nie używaj tego przy tunelu, który ma chronić ruch w obcych sieciach.

## Kłopoty

### Sieci się pokrywają

Przed połączeniem program porównuje sieci tunelu z siecią lokalną i innymi tunelami. Gdy coś na siebie nachodzi, możesz:

- puścić nowym tunelem tylko wybrane adresy,
- rozłączyć drugi tunel,
- połączyć mimo to albo skierować w tunel całą sieć.

Przycisk **Rozwiąż** przy działającym tunelu najpierw pyta, a rozłącza go na chwilę dopiero po Twoim wyborze.

Gdy tunel łączy się sam, program używa poprzedniego wyboru. Bez niego nie łączy i pokazuje powiadomienie.

### Tunel się zawiesił

Każdy tunel to osobny proces. Gdy przestanie odpowiadać, program po pół minuty sam łączy go od nowa. W **Ustawieniach** są przyciski, które kończą tunel od razu. Gdy zawiesi się samo okno, uruchom program drugi raz. Zaproponuje zakończenie poprzedniego.

### Dziennik

Szczegóły i dziennik otworzysz pod opisem tunelu. Jest też w pliku WG-Frog.log obok programu, a dziennik usługi w `C:\Program Files\WG-Frog\dane`. Zapisuje też utratę i powrót odpowiedzi serwera. Zostają trzy starsze pliki, na przykład WG-Frog.1.log. Nie ma w nich kluczy, ale są nazwy tuneli i adresy.

## VXLAN i MikroTik

VXLAN przenosi przez tunel całą sieć lokalną, razem z DHCP. Potrzebny jest router, który to obsługuje, na przykład MikroTik z RouterOS 7.

1. W oknie tunelu zaznacz **Dołącz VXLAN**.
2. Podaj adres routera w tunelu, VNI oraz nazwy mostu i interfejsu WireGuard na routerze. Zapisz.
3. Kliknij **MikroTik…** pod rysunkiem drogi. Dostaniesz polecenia do wklejenia i takie, które je cofają.

- VXLAN działa w jednym tunelu naraz, bo używa jednej karty sieciowej.
- Karty FrogVXLAN nie łącz mostkiem z kartą Ethernet w Windows. Może powstać pętla w sieci.
- VXLAN bez WireGuarda nie jest szyfrowany.

### VXLAN czeka na router

WireGuard działa, ale VXLAN czeka na router albo karta ma adres 169.254…? Sprawdź po kolei:

- **Antywirus z własną zaporą**, na przykład Norton albo ESET. Program dodaje regułę tylko do zapory Windows. W antywirusie zezwól na przychodzące UDP na port z ustawień VXLAN (zwykle 4789) z adresu routera w tunelu. W Nortonie trzeba było też oznaczyć sieć tunelu (karta „Frog-” i nazwa tunelu) jako prywatną. Rób tak tylko z siecią, której ufasz.
- **Port na routerze.** Polecenia z wersji starszych niż 0.9.3 nie podawały go przy adresie komputera, a RouterOS przed 7.18 wpisywał wtedy 8472. Sprawdź to poleceniem `/interface vxlan vteps print detail`. Port ma być taki sam jak w tunelu.

## Zabezpieczenia

Klucze są zaszyfrowane dla Twojego konta Windows. Na innym komputerze albo po ponownej instalacji Windows takich tuneli nie da się odczytać. Są na to dwa sposoby:

- **Hasło główne** (Ustawienia, Zabezpieczenia): na nowy komputer kopiujesz plik WG-Frog-sejf.json i raz podajesz hasło. Wersja z pliku .zip trzyma go w folderze programu, a zainstalowana w `%LOCALAPPDATA%\WG-Frog`.
- **Eksport…** pod listą: zapisuje tunele do pliku .wgfrog z hasłem albo do .zip z plikami .conf bez szyfrowania.

Hasła nie da się odzyskać. Bez niego nie otworzysz tuneli na innym komputerze ani po ponownej instalacji Windows.

Po ustawieniu hasła możesz dodać PIN i wybrać, kiedy program ma o niego pytać. Po 5 błędnych próbach działa już tylko hasło.

- PIN zatrzymuje osobę, która usiądzie do odblokowanego komputera. Nie zatrzyma innego programu działającego na Twoim koncie.
- **Pytaj o hasło główne po każdym uruchomieniu programu** sprawia, że samo konto Windows nie wystarczy do otwarcia pliku z tunelami.
- Nazwy tuneli, ustawienia VXLAN i dziennik są zawsze otwartym tekstem.

## Co zmienia w Windows

- Karty tuneli `Frog-nazwa`, które znikają po rozłączeniu razem z adresami, trasami i DNS.
- Karta FrogVXLAN, jeśli używasz VXLAN-u. Usuwa ją przycisk w **Ustawieniach**.
- Sterowniki WireGuard i TAP-Windows6.
- Reguły zapory „FrogVXLAN (…)”, tylko dla tego programu, na czas działania okna albo usługi.
- Zadanie „WG-Frog - start z Windows” w Harmonogramie i folder `C:\Program Files\WG-Frog-okno`, jeśli włączysz start po zalogowaniu.
- Usługa WG-Frog i folder w Program Files, jeśli jakiś tunel łączy się przed zalogowaniem.

Obok programu powstają pliki WG-Frog-tunele.json albo WG-Frog-sejf.json oraz WG-Frog.log. Zainstalowany program trzyma je w `%LOCALAPPDATA%\WG-Frog`.

Tunel z całym internetem (0.0.0.0/0, a dla IPv6 także ::/0) działa, ale po jego rozłączeniu ruch idzie zwykłą drogą. Program nie ma blokady takiego ruchu.

Program można uruchomić z parametrem `--connect nazwa` i od razu połączyć wskazane tunele.
