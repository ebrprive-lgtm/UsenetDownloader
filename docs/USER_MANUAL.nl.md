# Usenet Downloader

[English](USER_MANUAL.md) | **Nederlands**

### Gebruikershandleiding voor Windows x64

Download de nieuwste [zelfstandige Windows x64-release](https://github.com/ebrprive-lgtm/UsenetDownloader/releases/latest).

> **Alleen voorbeeldgegevens:** Alle servernamen, gebruikersnamen, paden en downloadnamen in deze handleiding zijn fictief. `news.example.net` is een gereserveerd voorbeelddomein. Vervang de voorbeelden in de app door de gegevens van je eigen provider; gebruik ze niet als echte verbindingsgegevens.

![Illustratie van het hoofdvenster van Usenet Downloader met fictieve downloads](images/main-window.svg)

## Wat doet de app?

Usenet Downloader leest NZB-bestanden, haalt de bijbehorende artikelen op via NNTP en stelt de bestanden samen in de map die je hebt gekozen. Je kunt meerdere NZB-bestanden tegelijk in de wachtrij zetten, het aantal verbindingen met je provider beperken, downloads annuleren en optioneel PAR2 gebruiken om downloads te controleren of te herstellen.

| Functie | Beschrijving |
| --- | --- |
| NZB's toevoegen | Blader naar een of meer `.nzb`-bestanden of sleep ze naar de app. |
| Importeren uit RAR | Sleep een `.rar`-archief naar de app om de NZB-bestanden erin toe te voegen. Andere bestanden in het archief worden genegeerd. |
| Downloads volgen | Elke NZB in de wachtrij heeft een eigen status en voortgangskaart; kaarten en logs blijven tussen sessies bewaard. |
| Downloads beheren | Annuleer een actieve download, probeer een mislukte download opnieuw, beperk de bandbreedte of stel een lokaal downloadvenster in. |
| Schijfruimte controleren | Schat de grootte van geselecteerde NZB's en vraag om bevestiging als de bestemming mogelijk onvoldoende ruimte heeft. |
| Meldingen ontvangen | Toon een Windows-melding wanneer een download is voltooid of mislukt, met een knop om de downloadmap te openen. |
| Gedownloade RAR-bestanden uitpakken | Probeer de wachtwoorden uit Settings op volgorde en open het archief met de standaardapp als geen ervan werkt. |
| Bestanden herstellen | Configureer optioneel `par2.exe` om PAR2-sets te controleren en te herstellen. |

## 1. Configureer je NNTP-server

1. Open **Settings** met de tandwielknop in het hoofdvenster. Instellingen worden in een apart venster geopend.
2. Vul de servernaam, poort, TLS-instelling en eventueel je gebruikersnaam en wachtwoord in.
3. Kies een downloadmap.
4. Stel de verbindingslimieten in volgens de voorwaarden van je provider.
5. Kies **Test connection**. Een geslaagde test wordt groen weergegeven; een mislukte test rood. Beweeg de muis over het resultaat voor de volledige reden.
Instellingen worden automatisch opgeslagen terwijl je ze wijzigt. Kies **Close** rechtsboven wanneer je klaar bent.
De knop **Add NZB** wordt pas ingeschakeld nadat **Test connection** met de huidige serverinstellingen is geslaagd. Als je de servernaam, poort, TLS, gebruikersnaam of het wachtwoord wijzigt, moet de test opnieuw slagen.

De instellingen hebben een indeling met twee kolommen: kies links **Usenet-server**, **Downloads**, **Archief uitpakken**, **PAR2-herstel** of **Logging**.
In **Logging** staan NZB-inleesstappen, bestandsfasen, downloadresultaten, PAR2-controles, RAR-uitpak-/wachtwoordpogingen en stappen/fouten van verbindingstests van de huidige appsessie. Niet elk artikel of voortgangspercentage wordt gelogd. Wachtwoorden zelf worden nooit gelogd. Gebruik **Clear** of **Copy**; het geheugenlogboek bewaart maximaal 500 recente gebeurtenissen. Elke downloadkaart heeft ook een eigen blijvende log met de laatste 200 gebeurtenissen; **Clear** wist de kaartlogs niet.

De illustratie hieronder toont verzonnen gegevens. TLS op poort `563` is een veelgebruikte configuratie, maar dit verschilt per provider. Volg de instructies van je provider.

![Illustratie van Settings met fictieve NNTP-gegevens](images/settings-window.svg)

| Instelling | Betekenis |
| --- | --- |
| **Server name** | De NNTP-hostnaam van je provider. |
| **Port** | De NNTP-poort die je provider opgeeft. |
| **Use TLS encryption** | Schakel versleutelde NNTP in als je provider dit vereist. |
| **Username / Password** | Optionele accountgegevens. Het wachtwoord wordt gemaskeerd ingevoerd. |
| **Archive passwords** | Optionele RAR-wachtwoorden, één per regel. Ze worden opgeslagen in Windows Password Vault. |
| **Download folder** | Bestemming voor samengestelde bestanden en PAR2-herstelbestanden. |
| **Threads per download** | Het maximale aantal artikel-downloadtaken voor één NZB tegelijk. |
| **Maximum server connections** | Gedeelde limiet voor verbindingen over alle actieve NZB-downloads. |
| **Simultaneous downloads** | Het maximale aantal NZB-taken dat de app tegelijk verwerkt. |
| **Maximum download speed** | Gedeelde bandbreedtelimiet in KB/s; `0` betekent onbeperkt. |
| **Download schedule** | Optioneel tijdvenster volgens de lokale klok; vensters over middernacht worden ondersteund. Buiten het venster starten geen nieuwe artikelverzoeken; lopende verzoeken worden eerst afgerond. |
| **Desktop notifications** | Toon een Windows-melding wanneer een download is voltooid of mislukt. |
| **PAR2 executable** | Pad naar `par2.exe`, of laat de standaardwaarde staan als het programma via `PATH` beschikbaar is. |

### Voorbeeldinstellingen (fictief)

| Veld | Voorbeeldwaarde |
| --- | --- |
| Server | `news.example.net` |
| Poort / TLS | `563` / ingeschakeld |
| Gebruikersnaam | `demo-user` |
| Wachtwoord | `********` |
| Downloadmap | `C:\Users\Example\Downloads\Usenet` |
| Threads / verbindingen / gelijktijdige NZB's | `4` / `8` / `2` |
| PAR2-programma | `par2.exe` |

De voorbeeldgebruikersnaam en het voorbeeldwachtwoord zijn tijdelijke aanduidingen, geen inloggegevens. Instellingen worden opgeslagen voor het huidige Windows-account; het wachtwoord wordt apart bewaard in Windows Password Vault. De verbindingstest stopt na 15 seconden als er geen antwoord is.

## 2. NZB-bestanden toevoegen

### Bladeren

Kies **Add NZB** in het hoofdvenster en selecteer een of meer NZB-bestanden.

### Slepen en neerzetten

- Sleep `.nzb`-bestanden ergens op het hoofdvenster om ze aan de wachtrij toe te voegen.
- Een NZB waarvan het bronpad al in de wachtrij staat of eerder is toegevoegd, wordt niet opnieuw gedownload; de app meldt dat het bestand is overgeslagen.
- Sleep een `.rar`-archief naar het venster om de NZB-bestanden erin te vinden en toe te voegen. Het archief zelf en alle andere bestanden worden genegeerd.
- NZB-bestanden uit een RAR-archief worden tijdelijk uitgepakt en verwijderd zodra de download is voltooid, geannuleerd of mislukt.
- Om de uitpakgrootte te beperken, mag elk ingesloten NZB-bestand maximaal 32 MiB groot zijn. Alle ingesloten NZB-bestanden samen mogen maximaal 128 MiB per archief zijn. Beschadigde, versleutelde of te grote archieven geven een importfout.

Als de wachtrij leeg is, verschijnt er een herinnering in het midden van het downloadgebied. Ontbreekt de Usenet-server of het PAR2-programma, dan wordt dit vermeld en verschijnt er een knop **Open Settings**. NZB's toevoegen kan pas nadat een Usenet-server is ingesteld. Als `par2.exe` ontbreekt, wordt dat gemeld, maar downloads kunnen zonder PAR2-herstel gewoon worden toegevoegd. Nieuwe downloads komen bovenaan de lijst te staan.

## 3. De wachtrij volgen en beheren

![Illustratie van geslaagde, actieve en mislukte downloads met fictieve bestandsnamen](images/main-window.svg)

- De **voortgangsbalk en status** tonen de huidige activiteit voor elke NZB.
- **Overdrachtsgegevens** tonen de snelheid, verstreken tijd en een geschatte resterende tijd zodra er genoeg informatie over de artikelformaten beschikbaar is.
- De huidige appversie staat in kleine tekst rechtsonder in het venster.
- Als GitHub een nieuwere stabiele release heeft, verschijnt er direct links van de versie een downloadlink. Voor het controleren op updates is een internetverbinding nodig.
- Een **groene kaart** betekent dat de download is voltooid. Een **rode kaart** betekent dat deze is mislukt of geannuleerd. Actieve downloads hebben een neutrale achtergrond.
- **Waarschuwingen** worden klein op de kaart getoond, ook als er eerst waarschuwingen waren en de download later is mislukt. Beweeg de muis over de samenvatting voor de volledige tekst als deze is afgekapt.
- Kies **Log** op een kaart om het brede, aanpasbare logvenster te openen. Gebruik **Copy** om de log te kopiëren; de positie en grootte van het venster worden tussen sessies onthouden.
- Kies **Pause** of **Resume** op een actieve kaart om artikelverzoeken tijdelijk te stoppen of voort te zetten. Een artikel dat al wordt opgehaald, kan eerst nog worden voltooid.
- Gebruik de knoppen **omhoog** en **omlaag** op kaarten in de wachtrij om te bepalen welke download als volgende start.
- Kies de **X** op een actieve kaart om de download te annuleren. Dit stopt die download, maar verwijdert geen bestanden die al zijn opgeslagen.
- Kies **Retry** op een mislukte of geannuleerde kaart of een waarschuwingskaart met onbeschikbare artikelen om het opnieuw te proberen met de huidige instellingen. Succesvol opgehaalde artikelen worden opgeslagen en hergebruikt; voltooide uitvoerbestanden worden niet opnieuw opgehaald of samengesteld. Tijdelijke NNTP-/netwerkfouten krijgen een beperkt aantal automatische nieuwe pogingen.
- Als de yEnc-metadata dit toestaat, kan de app een gedeeltelijk uitvoerbestand samenstellen terwijl artikelen ontbreken. Opnieuw proberen werkt dat gedeeltelijke bestand bij; als het bestand buiten de app is gewijzigd, blijft het bestaande bestand behouden en wordt een nieuwe bestandsnaam gebruikt.
- Kies de **X** op een afgeronde kaart om de kaart en de bijbehorende opgeslagen log te verwijderen. Het gedownloade bestand blijft staan.
- Kies **Clear history** om alle afgeronde, mislukte en geannuleerde kaarten en hun logs te verwijderen. Gedownloade uitvoerbestanden blijven staan.
- Kies de knop **play** om het eerste beschikbare resultaatbestand met de bijbehorende Windows-app te openen. Uitvoerbare bestanden (`.exe`) en PAR2-bestanden worden niet geopend. Bij een gedownload `.rar`-bestand probeert de app de Archive passwords uit Settings op volgorde, pakt het archief uit naar een nieuwe map naast het archief met de oorspronkelijke NZB-bestandsnaam (zonder extensie) en opent die map. Mislukken alle wachtwoorden, dan opent de app het RAR-bestand met de standaard Windows-app. Nadat een resultaat van een geslaagde download is geopend, verwijdert de app de bijbehorende gedownloade RAR-delen en PAR/PAR2-bestanden.
- Kies de **mapknop** naast **Add NZB** om de ingestelde downloadmap te openen.
- Kies de **tandwielknop** om Settings te openen.
- Sleep het lege gebied naast de appnaam om het venster te verplaatsen; dubbelklik daar om te wisselen tussen volledig scherm en venstermodus.
- Kies de knop **Close** naast Settings om de app af te sluiten.

Downloadkaarten en hun logs worden tussen appsessies bewaard. Afgeronde, geannuleerde en mislukte kaarten keren terug met hun laatste status. Een download die actief was toen de app werd afgesloten, keert terug als onderbroken met een knop **Retry**; deze wordt niet automatisch hervat, maar bij opnieuw proberen worden opgeslagen artikelen hergebruikt. De volgorde van de wachtrij blijft bewaard.

## 4. Gelijktijdige downloads instellen

Gebruik de verbindingsinstellingen om de snelheid af te stemmen op de limieten van je provider:

1. **Threads per download** bepaalt hoeveel artikelen per NZB parallel worden opgehaald.
2. **Maximum server connections** is het totale aantal NNTP-verbindingen dat door alle actieve NZB's wordt gedeeld.
3. **Simultaneous downloads** bepaalt hoeveel NZB-taken tegelijk worden uitgevoerd.
4. **Maximum download speed** beperkt het gecombineerde verkeer van alle actieve downloads; stel dit in op `0` voor onbeperkt.
5. Schakel **Only download during this time window** in om het ophalen van artikelen buiten het opgegeven lokale tijdvenster te pauzeren. `22:00` tot `07:00` is bijvoorbeeld een venster dat over middernacht loopt.

Met de fictieve waarden `4` threads, maximaal `8` verbindingen en `2` gelijktijdige NZB's kunnen twee downloads samen maximaal acht verbindingen gebruiken. NZB's in de wachtrij starten in de getoonde volgorde; gebruik de knoppen omhoog/omlaag om ze te verplaatsen. De limieten van je provider zijn leidend; verlaag deze waarden als je provider verbindingen weigert of beperkt.

Als een NZB segmentgroottes bevat, schat de app vóór het toevoegen de benodigde ruimte en vraagt om bevestiging wanneer er mogelijk onvoldoende ruimte is of de beschikbare ruimte niet kan worden gecontroleerd. Meldingen bij voltooide of mislukte downloads kunnen worden uitgeschakeld in **Downloads**.

## 5. PAR2-herstel gebruiken (optioneel)

Voor PAR2-herstel is het externe programma `par2cmdline` nodig; dit is niet in de app ingebouwd.

1. Download de officiële [Windows-release van Parchive par2cmdline](https://github.com/Parchive/par2cmdline/releases/latest).
2. Pak `par2.exe` uit.
3. Blader in Settings naar `par2.exe`, of laat de standaardwaarde staan als het programma via `PATH` beschikbaar is.
4. Sla de instellingen op. Nadat een NZB-download is afgerond, controleert de app alleen de PAR2-sets die bij die NZB zijn gedownload. Achtergebleven sets van andere downloads worden niet opnieuw geprobeerd.

Herstelbestanden worden alleen verwijderd nadat PAR2 een geslaagde controle of reparatie meldt. Als het programma ontbreekt, de set beschadigd is of er onvoldoende herstelgegevens zijn, bewaart de app de herstelbestanden en wordt er een waarschuwing getoond. Nadat een resultaat van een geslaagde download is geopend, verwijdert de app de resterende RAR/PAR-bestanden van die download.

## Problemen oplossen

| Probleem | Controleer dit |
| --- | --- |
| De verbindingstest mislukt | Controleer bij je provider de hostnaam, poort, TLS-instelling, gebruikersnaam en het wachtwoord. Beweeg de muis over het rode resultaat voor details. |
| Downloads zijn traag of worden geweigerd | Verlaag het aantal threads, de maximale verbindingen of het aantal gelijktijdige downloads om binnen de limieten van je provider te blijven. |
| Een RAR-archief geeft een fout | Controleer of het archief leesbaar en niet met een wachtwoord beveiligd is, en of de NZB-bestanden binnen de groottelimieten vallen. |
| PAR2-bestanden blijven staan | Controleer of `par2.exe` beschikbaar is en of de PAR2-set voldoende herstelgegevens bevat. Bestanden blijven bewust staan als herstel niet bevestigd kan worden. |
| Een bestand opent niet met de play-knop | De app opent alleen bestaande resultaatbestanden die geen `.exe` of `.par2` zijn. Installeer een Windows-app die het bestandstype kan openen. |

## Privacy

Deze handleiding bevat geen echte NNTP-servergegevens of persoonlijke paden. Alle voorbeeldgegevens zijn fictief. Deel geen providergegevens in schermafbeeldingen, ondersteuningsverzoeken of gedeelde logbestanden.
