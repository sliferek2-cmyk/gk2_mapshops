# GK2 City Shop Markers 0.1.2 (wersja testowa)

Małe ikony odbudowanych sklepów na oryginalnej dużej mapie Graveyard Keeper 2. Własne kolorowe piktogramy pixel art (16×16, przezroczyste tło, ciemny kontur sylwetki), np. ryba, apteczka, mikstura, chleb, kufel, kowadło, koszula, klejnot, pierścień, krzesło, marchew. Nieznany rodzaj ma neutralny symbol stoiska. Pod kursorem: nazwa z lokalizacji gry i poziom budynku. Ikony nie przechwytują kliknięć ani przeciągania mapy.

Mod czyta zapisane dane obiektów świata, także istniejącego zapisu, i uwzględnia wyłącznie aktywne budynki typu Vendor z poziomem większym od zera oraz vendorId. Pozycja pochodzi z WgoData, nie ze współrzędnych NPC ani stałej listy parceli. Mapa odświeża się po otwarciu, przerysowaniu lub zakończeniu odbudowy. Bez modyfikowania zapisów i Assembly-CSharp.dll.

## Instalacja (Windows, BepInEx 5)

Zalecane: GK2 Mod Manager, pozycja City Shop Markers. Ręcznie: wypakuj repozytorium do folderu mody w katalogu gry, zamknij grę, uruchom Zbuduj-i-zainstaluj.cmd (można przeciągnąć katalog gry na CMD). Skrypt kompiluje lokalnie, korzystając z bibliotek już dostępnych w grze oraz systemowego csc.exe. Nie pobiera i nie rozpowszechnia bibliotek gry. Instaluje GK2.CityShopMarkers.dll do BepInEx/plugins/GK2.CityShopMarkers/.

Ścisła bramka SHA-256: 7f8170ceee77ca3750aae1532a989f696742ecccb16491090dffb3f52099dfa4 (wariant GK2 Fixes, 1.013.6). Inne wersje pozostają nieaktywne. Nie omijaj bramki. Brak automatycznej aktualizacji istniejącego DLL.

Konfiguracja BepInEx/config/pl.mapshops.gk2.cfg: Wlaczony, RozmiarIkony (domyślnie 16, zakres 10–40), Podpowiedz, PrzypisaniaIkon. Nowy klucz rozmiaru celowo nie przejmuje starego domyślnego Rozmiar=28. Ustawienia zmieniaj przy wyłączonej grze. Odinstalowanie: przy zamkniętej grze usuń folder GK2.CityShopMarkers z plugins.

## Status i testy

Analiza statyczna dostarczonego Assembly-CSharp.dll: MapPageWidget.Redraw/UpdatePlayerPos, GUIElements.WorldMin/WorldMax, WorldData.gameSceneDataList, GameSceneData.wgoDataList, WgoData.TownBuildingWgoComponent/Position, TownBuildingWgoComponent.IsActive/TierIndex/TownBuildingDef, TownBuildingDef.vendorId/iconId, TownSystem.CreateTownBuildingOnWgo. Projekcja X/Z odpowiada kodowi znacznika gracza. Wykrywanie typów i wybór symboli zależą od danych balansu/lokalizacji, których nie było w przesłanej bibliotece.

Nie kompilowano z pełnym zestawem bibliotek Unity/BepInEx i nie uruchomiono gry. To prototyp do weryfikacji na kopii zapisu. Sprawdź build.log oraz BepInEx/LogOutput.log. Na mapie sprawdź ryby, aptekarza, inne sklepy, nowe i niewybudowane parcele, zmiany poziomu, ponowne otwieranie mapy, brak duplikatów, zgodność pozycji, przewijanie, zmianę rozmiaru okna i zgodność z pozostałymi modami. W razie błędu wyłącz mod w konfiguracji i zachowaj log. Nie instaluj równocześnie innego moda dodającego te same znaczniki bez testu konfliktów.

### 0.1.1

Poprawka na podstawie rzeczywistego build.log z instalacji 0.1.0: zamieniono oba wywołania Harmony.UnpatchAll(Guid) na UnpatchSelf() (CS0619), dodano odwołanie do UnityEngine.UIModule.dll oraz sprawdzenie obecności pliku (CS0012, CS1070). Nie zmieniono bramki SHA-256 ani logiki znaczników. Ponowna kompilacja i test w grze na Windows nadal wymagane.

### 0.1.2 – małe przezroczyste ikony

Użytkownik potwierdził wyświetlanie znaczników w 0.1.1. W 0.1.2 nie zmieniono mechanizmu wykrywania budynków, projekcji ani położenia znaczników. Usunięto ciemne kafle, dodano 19 własnych wielokolorowych symboli i rozpoznawanie rodzaju po identyfikatorze budynku/sprzedawcy, ikonie lub nazwie. Nieznane typy otrzymują symbol stoiska, nie losowy zawód. Dokładne identyfikatory pochodzą z danych gry, więc ich pełna klasyfikacja wymaga testu na zapisie. W logu BepInEx pojawia się linia `City Shop Markers: sklep id=... | vendor=... | icon=... | character=... | label=... | symbol=...` raz na kombinację. Konfiguracja `PrzypisaniaIkon` pozwala przypisać dokładne ID do rodzaju, np. `rzeczywisty_id=fish;inny_id=medicine` (przykładowe ID zastąpić danymi z logu). Kategorie: fish, medicine, potion, bread, beer, anvil, shirt, gem, ring, chair, carrot, meat, book, wood, stone, market, flower, bag, scroll.

Aktualizacja: zamknij grę, przenieś poprzedni folder `BepInEx/plugins/GK2.CityShopMarkers` poza katalogi BepInEx/plugins i patchers (np. do mody/_kopie_pluginow), następnie zainstaluj 0.1.2 menedżerem. Nie usuwaj configu ani zapisów. Menedżer nie nadpisuje istniejących DLL automatycznie. Zachowano poprawki kompilacji 0.1.1 i ścisłą bramkę SHA. Wersja 0.1.2 nie była kompilowana ani uruchamiana w Windows; potrzebny test wyglądu i nazw w grze.
