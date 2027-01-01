# ScenarioServer

En lille ASP.NET Core Web API til figurer i Open WebUI. Filteret sender model-id, tilgængelige promptvariabler og, for gemte samtaler, chat-id og eventuelt besked-id. Ved første opslag får chatten sin egen kopi af et scenarie. Modellen får figurens `systemPrompt` ved hvert kald. I en gemt chat får den som standard hele scenen én gang og derefter kun ændringer fra serveren. Samtalehistorikken bliver i Open WebUI.

## Prøv lokalt

Brug .NET 10 SDK eller nyere med ASP.NET Core 10-runtime. Kør fra løsningsmappen i PowerShell.

```powershell
dotnet run --project .\ScenarioServer
```

Åbn [Scenebogen](http://127.0.0.1:5188/admin/) i browseren. Adminfladen ligger i [wwwroot/admin](ScenarioServer/wwwroot/admin) og kører direkte fra API'et uden et separat frontendprojekt eller en Node-server.

Du kan også åbne [ScenarioServer.http](ScenarioServer/ScenarioServer.http) i din editor eller køre følgende i et andet PowerShell-vindue.

```powershell
$uri = 'http://127.0.0.1:5188/api/prompt'
$body = @{ model = 'agnes-fyr'; localTime = '13:41'; weather = 'rain' } | ConvertTo-Json
$prompt = Invoke-RestMethod -Method Post -Uri $uri -ContentType 'application/json' -Body $body
$prompt.systemPrompt
$prompt.context
```

Du får Agnes' personlighed, scenen ved fyrtårnet, dagens tøjsæt og regnvejret. Tilføj `routineOnly = $true` i forespørgslen for at se døgnrytmens aktivitet. Prøv `06:30` for at se standarden eller `08:59` og `09:00` for at se skiftet fra morgen til formiddag. Slet `localTime` og `weather` for at bruge serverens normale valg.

## Brug Scenebogen

Adminfladen åbner på engelsk som **Scenebook**. Vælg **Dansk** nederst i sidemenuen eller ved login. Browseren husker sproget på denne adresse. Valget gælder menuer, formularer og visning af tal og datoer. Figurernes navne, aktiviteter, scenarier og prompttekster bevarer deres eget sprog. Vejledningen her bruger de danske menunavne.

Ved **Tema** i sidemenuen og på loginskærmen kan du vælge lyst tema (sol), følge systemets tema (skærm) eller vælge mørkt tema (måne). Som standard følger Scenebogen enhedens tema og skifter automatisk, når det ændres. Browseren husker valget for denne adresse og deler det med dine andre åbne faner.

1. Vælg **Ny figur** og angiv navn og systemprompt. Du kan vælge et portræt og et banner ved oprettelse eller under **Profil → Rediger figur**. Vælg en PNG, JPG eller WebP på højst 12 MB. Træk billedet med musen eller fingeren, eller brug piletasterne. Zoom med skyderen eller musehjulet. Vælg **Brug udsnit** og gem figuren. **Justér udsnit** bruger den valgte original, så længe formularen er åben. Beskæringen foregår lokalt i browseren. Når du gemmer, modtager serveren kun det valgte udsnit som PNG (portræt 512 × 512, banner 1600 × 320). Vil du senere have mere af originalen med, skal du vælge filen igen. Billederne vises kun i Scenebogen. Figurens id forbliver det samme ved navneskift.
2. Gå til **Garderobe → Tilføj tøj**. Vælg en plads og markér de kategorier, der passer til tøjet. Skriv gerne en beskrivelse som »en mørkeblå sømandshue«. Uden beskrivelse bruges navnet.
3. Under **Tøjsæt → Nyt tøjsæt** vælger du **Tilføj lag** ved den ønskede plads. Start inderst, og brug pilene til at flytte lagene. Hvert lag kan være en bestemt del eller **Tilfældig** med egne kategorier. Du kan bruge samme del flere gange. Sættets egne kategorier bruges ved lodtrækning om hele sæt.
4. Tilføj perioder under **Døgnrytme**. Skriv hver mulig aktivitet i sit eget felt, og vælg [hvordan tøjet findes](#tøjkategorier). Opret gerne [overlappende perioder](#overlappende-perioder), når aktiviteterne kræver forskelligt tøj. Standardrækken dækker huller i døgnet, også hvis der slet ingen perioder er.
5. Hvis du vil have særlige åbninger, så opret dem under **Mulige scenarier**. Du kan vælge et portræt og et banner både ved oprettelse og redigering. Brug samme lokale beskæring som til figurerne. Nye chats gemmer scenariets billedreferencer, så de beholder deres billeder i **Aktive scenarier** og **Arkiv**, også hvis du senere ændrer skabelonen. Angiv en **Chance (%)** og markér de figurer, der kan starte her. Angiv eventuelt start- og sluttid for hver figur samt vejrregler. To tomme tidsfelter betyder hele døgnet. Under **Tøj og frisurer** kan du vælge tøj og [frisure](#udseende-og-frisurer) for hver deltager. En tom liste bruger figurens døgnrytme. Fjerner du en deltager og gemmer, fjernes også deltagerens valg fra scenariet.
6. Under **Modeller** kobler du et præcist model-id fra Open WebUI til en figur. Vælg **Automatisk ved chatstart** eller en fast scene. Et fast valg tilsidesætter deltagerregler, klokkeslæt og chance. Scenariet skal stadig være slået til og gælde på den valgte ugedag.
7. Brug **Prøv prompt** til at simulere dato, tid, vejr, figur og scenarie. Ved **Automatisk ved chatstart** viser prøven de faktiske chancer for figuren på det valgte tidspunkt. **Prøv en ny chat** trækker lod igen. Vælg **Døgnrytme** eller et bestemt scenarie for at afprøve det direkte. Prøven virker også uden modeller eller scenarier, gemmes ikke og kalder ingen sprogmodel. Kun knappen [Start scenarie](#start-en-chat-fra-scenebogen) efterfulgt af din bekræftelse opretter en chat.
8. Under **Aktive scenarier** kan du redigere udgangspunktet for en enkelt chat. Fold **Gemt ved scenens start** ud for at se eventuelle tekster om aktivitet, tøj og vejr. Skriv et kort resumé under **Seneste udvikling**, hvis du vil have det med sidst i konteksten. **Afslut scenarie** gemmer også ændringerne i den åbne formular og flytter scenariet til arkivet. Næste besked i samme chat starter herefter et nyt scenarie.
9. Åbn **Arkiv** nederst i menuen ved sprogvælgeren. Søg efter titel, figur, model eller chat-id. Her kan du læse scenens udgangspunkt, påklædning, frisurer og noter. Selve beskederne ligger fortsat i Open WebUI. Ældre kopier uden afslutningstidspunkt viser starttidspunktet.
10. **Genaktivér** flytter kopien tilbage til **Aktive scenarier** med samme chat-id. Er et andet scenarie aktivt i chatten, skal du først afslutte det. Ved næste besked får hver deltagende model den fulde scene én gang. **Slet** i arkivet fjerner kun den valgte scenariekopi permanent efter bekræftelse. Chatten i Open WebUI bevares.

Serveren validerer hele kataloget, før den gemmer de ændrede filer. En gammel version fra en anden fane afvises med HTTP 409. Opdatér siden efter manuelle filændringer. Fjern henvisninger til et tøjsæt i perioder, standard og scenarier, før du sletter det.

Standardadgang til admin-API'et kræver en lokal forbindelse med værtsnavnet `localhost`, `127.0.0.1` eller `[::1]`. Ved adgang udefra eller via en reverse proxy skal du sætte `Scenario__AdminKey` og bruge HTTPS. Nøglen bliver da også krævet lokalt og holdes i fanens hukommelse. Brug en anden nøgle end `Scenario__ApiKey`, der er beregnet til promptkald fra Open WebUI. Adminfladen sender `X-Scenario-Admin: 1`, eventuelt `X-Admin-Key` og ved gemning også den seneste `ETag` som `If-Match`.

### Find figurer og skift visning

Klik på **Figurer** i sidemenuen eller øverst på en figurs side for at se alle figurer som kort. Søg på navn, id, rolle eller teksten på kortet. Kortet viser et kort uddrag af figurens udseende eller, hvis det mangler, starten af systemprompten. Klik på et kort for at åbne figurens døgnrytme.

I **Mulige scenarier** og **Aktive scenarier** kan du skifte mellem **Listevisning** og **Kortvisning** med knapperne ved overskriften. Browseren husker valget for hver side. Aktive og inaktive scenarier forbliver adskilt i begge visninger.

Scenebogen husker menupunkt, figur og fane lokalt i browseren. Efter F5 eller nyt login vender du tilbage til den gemte side. Hvis den valgte figur er slettet, åbnes figuroversigten. Adminnøglen og ufærdige formularer gemmes ikke.

### Figurark

Åbn en figur og vælg **Figurark** for at se dagens påklædning og frisure. Under **Aktive scenarier** åbner figurark-ikonet i stedet den pågældende chats gemte tøj og frisure. Begge steder vises de otte pladser, med lag fra inderst til yderst. Brug **Opdatér** efter en ændring eller **Åbn i nyt vindue** for at se arket ved siden af chatten. Det separate vindue følger adminfanen og lukker, når du lukker eller genindlæser den.

Selve arket virker uden billedserver. Med **Open WebUI** og **ComfyUI** tilsluttet under **Indstillinger** dannes det første billede automatisk. Har figuren flere modeller, vælger du en i arket. Browseren husker valget for figuren. Uden en tilknytning bruges promptmodellen fra ComfyUI-indstillingerne, hvis den findes. I en aktiv chat bruges altid chattens model.

Open WebUI får først en enkel liste over figurens tøj, med lag fra inderst til yderst og tomme pladser udeladt. Derefter følger frisure, navn, udseende og figurens systemprompt. Tøjlisten er udtømmende. Modellen får besked om kun at bruge de valgte dele og ignorere tøj fra figurens baggrund. En helt tom liste sendes som `Current clothes: none`. Modellen bliver bedt om at nævne de synlige dele tidligt i den engelske billedprompt. Når **Brug værktøjer fra Open WebUI** er slået til på koblingen, sendes modellens værktøjer, skills, filtre og relevante funktioner med. Billed- og videogenerering i Open WebUI udelades. Jobbet bruger sin egen session uden chat-id og markeres som skrivehjælp. Til dette ene kald med værktøjer bruges Open WebUIs [værktøjsvalg før svaret](https://github.com/open-webui/open-webui/blob/v0.14.1/backend/open_webui/utils/middleware.py#L3063-L3068) (`function_calling=legacy`), da [native værktøjer kræver streaming](https://github.com/open-webui/open-webui/blob/v0.14.1/backend/open_webui/utils/middleware.py#L4215-L4216). Værktøjer, der kræver en aktiv chat eller godkendelse i en browser, kan derfor være utilgængelige. Der oprettes ingen chat, og visningen fornyer ikke scenariets aktivitet.

ComfyUI bruger det gemte workflow i original opløsning. Billedet og en beskrivelse af de valgte lag gemmes i `Data/catalog.json.state/character-sheets` ved standardplaceringen. Samme figur med samme systemprompt, udseende, frisure og tøj kan genbruge billedet på tværs af chats og genstarter. Åbn eller opdatér arket efter et tøjskift. **Dan nyt billede** erstatter billedet for det aktuelle udseende, når det nye er klar. Et skift af model eller workflow kræver også denne knap, hvis du vil erstatte et eksisterende billede. Et påbegyndt job kan afsluttes, mens arket er lukket.

### Produktbilleder til garderoben

I **Garderobe** og **Tøjsæt** kan du vælge **Tegn med AI** på en enkelt del eller et enkelt sæt via stjerneknappen under blyanten. **Tegn alle** gælder hele den valgte fane, også ved søgning. Standardvalget er kun manglende billeder. Sæt flueben i **Tegn også eksisterende billeder om** for at erstatte dem. En mislykket gentegning bevarer det gamle billede. Du kan vælge en model, hvis flere er tilknyttet figuren.

Open WebUI skriver en engelsk produktprompt ud fra tøjets navn, plads og beskrivelse. Den bruger figurarkets værktøjsindstillinger. Figurens baggrund og chathistorik udelades. ComfyUI bruger det gemte workflow. Ved tilfældige lag vises et fast eksempel fra de matchende dele. Sæt helt uden match springes over.

Billederne gemmes sammen med figurarkets billeder på serveren. Køen fortsætter, når du skifter fane eller lukker browseren. Efter en servergenstart kan du bruge **Tegn alle** til at fortsætte med de manglende billeder. Ændrer du en dels navn, plads eller beskrivelse, kan du tegne den nye version og berørte sæt på ny.

Klik på et billede for at se det i fuld størrelse. På figurarket viser billedet ved overskriften et eksempel på grundsættet. Ved hver tøjplads vises de faktiske lag for dagen eller den valgte chat. Vælg **Opdatér**, hvis arket var åbent under tegningen.

### Aktivitet og arkiv

Under **Indstillinger → Automatisk arkivering** vælger du timer og minutter for to på hinanden følgende tidsrum. Hvert tidsrum kan være fra 1 minut til 365 dage.

- **Inaktiv efter** flytter en chat fra **Aktive** til **Inaktive** efter 5 timer uden aktivitet som standard.
- **Ekstra tid før arkivering** tæller fra det tidspunkt, hvor chatten bliver inaktiv. Med yderligere 5 timer arkiveres scenariet efter i alt 10 timer uden aktivitet.

Hvert scenarie får sin egen kopi af begge tidsrum, når det starter. Senere ændringer i indstillingerne gælder for nye scenarier. **Chats fra før opdateringen** bliver som hidtil inaktive efter fem timer og bliver stående uden automatisk arkivering. Ved næste aktivitet får de en kopi af de indstillinger, der gælder på det tidspunkt.

Et vellykket promptkald, en gemt redigering, en kommando der ændrer automatikken, en bekræftet automatisk opfølgning eller en genaktivering flytter begge frister. Det gælder også et promptkald med `sceneUpdate: "unchanged"`. Du kan læse listen, hente figurstatus og åbne chatten uden at ændre fristerne.

Under **Aktive scenarier** står de senest brugte chats øverst i hver gruppe. Både liste og kort viser tidspunkterne for inaktivitet og arkivering i den valgte tidszone. Listen opdateres hvert minut, mens den er synlig, og når du vender tilbage til fanen. Du kan også trykke **Opdatér**.

Serveren kontrollerer fristerne ved opstart og derefter mindst én gang i minuttet, også når scenarieautomatik er slået fra og browseren er lukket. Automatisk arkivering bevarer scenariet i **Arkiv** og lader chatten i Open WebUI være i fred. Du kan genaktivere scenariet fra arkivet med dets oprindelige tidsrum. Skriver du først en ny besked i den arkiverede chat, kan den starte et nyt scenarie.

Med en forbindelse under **Indstillinger → Open WebUI** vises **Åbn chat** i begge grupper. Knappen åbner `/c/{chatId}` i en ny fane på den valgte server. Adressen skal kunne nås fra browseren, og din konto skal have adgang til chatten.

#### Admin-API

Arkivets `archiveId` identificerer én kopi. Brug det id, som listen returnerer.

| Kald | Virkning |
| --- | --- |
| `GET /api/admin/active` | Hent alle åbne scenarier sorteret efter seneste aktivitet. Hvert scenarie har `inactiveAt` og `autoArchiveAt` (sidstnævnte er `null` indtil en ældre chat får aktivitet). |
| `GET /api/admin/active?grouped=true` | Hent `active` og `inactive` efter hver chats egne frister samt standarderne `inactiveAfterMinutes`, `archiveAfterInactiveMinutes` og `inactiveAfterHours` (evt. decimaltal). |
| `POST /api/admin/active/{id}` | Gem rettelser, og forny aktiviteten. |
| `POST /api/admin/active/{id}/archive` | Validér og gem samme felter som ved redigering, og arkivér kopien. |
| `GET /api/admin/archive` | Vis afsluttede scenarier med de nyeste først. |
| `GET /api/admin/archive/{archiveId}` | Hent scenariet og feltet `hasActive` for den tilhørende chat. |
| `POST /api/admin/archive/{archiveId}/restore` | Genaktivér kopien. Hvis chatten er optaget, bevares begge scenarier, og serveren svarer HTTP 409. |
| `DELETE /api/admin/archive/{archiveId}` | Slet denne arkivfil permanent. |

### Fælles svarformatering

Under **Indstillinger → Svarformatering** kan du skrive fælles regler for alle figurers svar. **Tilføj rollespilseksempel** tilføjer en redigerbar tekst om handlinger i kursiv og replikker uden anførselstegn. Den føjes til sidst, så du beholder dine egne instruktioner. Eksemplet følger sproget i adminpanelet, når du indsætter det.

Når du gemmer, gælder reglerne fra næste besked, også i åbne chats. Under **Prøv prompt → Fast systemprompt** kan du se teksten efter figurens personlighed og eventuelle udseende. Reglerne vejleder modellen. Tidligere beskeder bevarer deres formatering.

Tøm feltet og gem for at fjerne de fælles regler. Feltet er tomt som standard og gemmes som `replyFormatting` i kataloget. Du kan bruge de samme flettefelter som i figurens systemprompt.

### Udseende og frisurer

Under **Udseende → Rediger udseende** kan du skrive faste kendetegn som hårfarve, øjenfarve og højde. Teksten føjes til figurens systemprompt med en tom linje imellem. Hvis udseendet allerede står i din systemprompt, kan du selv flytte det til feltet for at undgå gentagelser.

Opret en frisure med **Tilføj frisure**. Giv den et navn som »Hestehale« og eventuelt en prompttekst som »Dit hår er samlet i en høj hestehale.« Uden tekst bruges navnet. Huer, diademer og andet tilbehør kan stadig ligge på pladsen **Hoved**.

Når en ny chat starter, vælger serveren én frisure pr. figur. Første valg på listen, der er udfyldt, gælder.

1. Deltagerens valg i scenariet.
2. Frisuren i den valgte periode eller standardperiode.
3. Frisuren på det valgte grundtøjsæt. Ekstra lag ændrer aldrig håret.
4. En tilfældig af figurens frisurer. Uden frisurer udelades afsnittet.

Vælg **Tilfældig frisure** direkte i en periode eller et scenarie for at trække lod blandt alle figurens frisurer uanset de efterfølgende valg. Ved overlap følger frisuren den periode, som aktiviteten blev valgt fra. Åbn **Prøv prompt** for at se resultatet.

En gemt chat beholder sin egen kopi af hver deltagers frisure, også efter ændringer i kataloget. Under **Aktive scenarier** kan du skifte eller fjerne den for én deltager. Ved `sceneMode: "changes"` får den pågældende figur ændringen i næste besked. Frisuren indgår i scenens kontekst. Både den og den faste beskrivelse understøtter Open WebUI-variabler.

I figurens JSON er `appearance` en tekst og `hairstyles` en samling med id, fx `{"loes":{"name":"Løst hår"},"hale":{"name":"Hestehale","description":"Dit hår er samlet i en høj hestehale."}}`. Perioder og tøjsæt bruger `"hairstyle":"hale"`. Scenarier bruger fx `"hairstyles":{"agnes":"hale"}`. Værdien `"*"` giver lodtrækning. Udelad feltet for at arve valget.

`GET /api/character/{id}` giver `appearance` og `hairstyle` med id, navn og eventuel beskrivelse. Brug `?chatId=…` for at se den gemte chats aktuelle valg for den figur, der startede samtalen. `POST /api/prompt` returnerer også den valgte `hairstyle`, når figuren har en.

## Tilslut Open WebUI

1. Under **Modeller** skal id'et matche Open WebUI-modellens id præcist. Store og små bogstaver tæller. Eksemplerne `Agnes` og `Birk` vælger automatisk. `agnes-fyr`, `agnes-kro` og `birk-kro` har en fast scene.
2. Opret en Function som administrator eller erstat indholdet af dit gamle filter med hele [scenario_filter.py](open-webui/scenario_filter.py) version 0.8.0. Gem og aktivér funktionen. For at bruge den uden **Global** skal du også redigere den ønskede model under **Workspace → Models**, markere filteret under **Filters** og gemme modellen. Se [Open WebUIs vejledning om filtre](https://docs.openwebui.com/reference/plugins/filter/).
3. Kontrollér `api_url` under filterets **Valves**. Standardadressen er `http://127.0.0.1:5188/api/prompt` fra Open WebUI-backenden. Start en ny samtale. Fjern eventuelle gamle døgnplaner fra modelopsætningen, når du har flyttet dem til kataloget. Filteret bevarer eksisterende systemtekst.
4. Start to gemte chats med samme figur. Tryk på **Opdatér** under **Aktive scenarier**. De to chats har hver sit id, også når de tilfældigt starter samme sted. Ret kun den enes **Seneste udvikling**, og fortsæt derefter begge samtaler.

Hvis du foretrækker **Global**, kan du begrænse opslagene under **Valves → model_ids**. Angiv eksempelvis `agnes` eller `agnes,birk`. Brug præcis de id'er, der vises i Debug, inklusive store og små bogstaver. Filteret springer andre modeller over inden netværkskaldet. Med tomt felt foretager filteret opslag for alle modeller, hvor Open WebUI kører det. Denne indstilling kan ikke aktivere et filter, som Open WebUI ikke kalder.

Filteret bruger først `__model__["id"]`, dernæst `metadata.model_id` og til sidst `body.model`. Det søger efter chat-id i `__chat_id__`, `__metadata__`, `__request__.state.metadata`, `body.metadata` og direkte i `body`. Det gennemgår felterne enkeltvis, så delvise metadata ikke skjuler et id. Det bruger aldrig et besked- eller sessions-id som chat-id. Se [Open WebUI om argumenter og Valves](https://docs.openwebui.com/reference/plugins/arguments-and-valves/) og [0.14.1-koden, der leverer filterets argumenter](https://github.com/open-webui/open-webui/blob/v0.14.1/backend/open_webui/utils/middleware.py#L2657-L2662).

Filteret springer baggrundsopgaver med `metadata.task` over. Det udelader id'er med præfikserne `temporary:`, `local:`, `channel:` og `folder:`, som beskrevet i [Open WebUIs håndtering af chat-id'er](https://github.com/open-webui/open-webui/blob/v0.14.1/backend/open_webui/utils/chat_id.py). Ukendte modeller går uændret igennem. Ved netværksfejl, timeout (som standard ét sekund) eller et ugyldigt svar logger filteret en advarsel og fortsætter uden figur og scene.

### Styr et scenarie fra chatten

Skriv én kommando som hele beskeden i en åben, gemt Open WebUI-chat. Brug den model, der startede scenariet. Hvis du har slået filteret til globalt, så udfyld `model_ids` for at reservere kommandoerne til dine rollespilsmodeller. Ellers opfanger filteret også fx `/help` på andre modeller.

| Besked | Hvad sker der? |
| --- | --- |
| `/help` | Viser kommandoerne lokalt. Kræver intet scenarie. |
| `/status` | Viser figur, scenarie, frisure, tøj og opfølgning, når oplysningerne findes. Flytter ingen ventetid. |
| `/pause 2h` | Udsætter opfølgninger i denne chat. Brug fx også `/pause 30m` eller `/pause 1d`. |
| `/stopautomation` | Slår opfølgninger fra i chatten, indtil du selv slår dem til igen. |
| `/startautomation` | Slår opfølgninger til igen eller ophæver en pause. Efter genaktivering bruges første ventetid. |
| `/endscenario` | Flytter scenariet til arkivet. Næste almindelige besked kan starte et nyt i samme chat. Open WebUI beholder chathistorikken. |

En pause kræver, at chatten har opfølgninger slået til. Vælg et helt antal minutter (`m`), timer (`h`) eller dage (`d`) fra 1 minut til 365 dage. Pausen overlever genstart og almindelige svar. Du kan se sluttidspunktet under **Aktive scenarier**. Når pausen udløber, gælder stadig den normale ventetid, lodtrækning og tilladelserne i skabelonen og Indstillinger.

Filteret sender en kvittering fra **Fortælleren** som [status i Open WebUI](https://github.com/open-webui/open-webui/blob/v0.14.1/backend/open_webui/socket/main.py#L1809-L1817) og en kort besked på skærmen. Det [afslutter den interaktive kørsel](https://github.com/open-webui/open-webui/blob/v0.14.1/backend/open_webui/main.py#L1644-L1663) før det sædvanlige modelsvar. Integrationen er skrevet til Open WebUI 0.14.1. Visning af status afhænger af klientens indstillinger. Selve kommandoen kan ses i historikken. Ved næste almindelige kald fjerner filteret tidligere kommandoer og deres tomme svar fra modelkonteksten. Open WebUIs egne baggrundsopgaver, fx opsummering før filteret, kan stadig læse historikken.

**Valgfri debugvisning** i filtrenes **Valves** virker efter et almindeligt svar. `show_scene_debug` viser scenens status og `show_recalled_memories` i Mem0 viser op til 500 tegn af de hentede minder. Begge er slået fra som standard. Brug kun visningen, når andre gerne må se oplysningerne på din skærm. [Outlet](https://github.com/open-webui/open-webui/blob/v0.14.1/backend/open_webui/utils/middleware.py#L4093-L4110) sender en midlertidig notifikation uden at ændre svarteksten. De relevante minder bliver stadig brugt i den aktuelle prompt som før. Mem0 1.5.4 springer søgning og lagring over for kommandoerne.

### Få skrivehjælp i Scenebogen

Skrivehjælpen bruger forbindelsen under **Indstillinger → Open WebUI**. Vælg en model fra Open WebUI, gerne en almindelig skrivemodel uden fast figurrolle. Modellen behøver ingen kobling under **Modeller**. Browseren husker det senest brugte model-id for hver Open WebUI-server.

- **Profil → Rediger figur → Udvid med AI**. Brug feltet **Fast systemprompt** til figurens baggrund. Hvis der allerede står noget, er **Behold systemprompten, og tilføj et afsnit om figurens fortid** valgt. Skriv fx »Fortæl, hvorfor Agnes altid lytter efter tågehornet«. Ret udkastet, og vælg **Tilføj afsnit**. Scenebogen føjer afsnittet til teksten i formularen. Fjern fluebenet for at få en samlet omskrivning. Ved oprettelse af en figur kan du få et første udkast ud fra navn, titel og en kort instruktion.
- **Udseende → Rediger udseende → Udvid med AI**. Beskriv fx, hvordan årene til søs har sat spor i Birks ansigt. Modellen får navn, titel og den aktuelle beskrivelse sammen med dine instruktioner. Den bliver bedt om at holde sig til faste kendetegn. Tøj og aktuelle frisurer vælges stadig separat.
- **Garderobe → Tilføj tøj → Opret med AI**. Vælg først en plads og eventuelt flere kategorier. Navn og prompttekst må være tomme. Har du udfyldt dem, kan du rette teksten i **Tøjtype og detaljer**. Skriv fx »sommerkjoler i hør« under **Overkrop** eller »lange nederdele i uld« under **Ben**. Du kan også vælge en kategori som **Kjoler** eller **Nederdele**. Ved en entydig bestilling af kjoler eller nederdele tjekker serveren også selve tøjtypen og prøver én ekstra gang ved fejl. Vælg 1–10 dele (standard 5) og sprog. Med **Hoved** får modellen automatisk besked om kun at foreslå hovedbeklædning, også uden instruktioner. Genkender serveren en tøjtype fra en anden plads, prøver den én ekstra gang. Tjek også selv forslagene, da kontrollen kun genkender almindelige danske og engelske tøjnavne. Med pladsen **Ben** kan du fx bede om »Arbejdsbukser i uld og sejldug til en fyrmester«. Vælg **Generér**, ret navne og prompttekster, og fjern flueben ved de dele, du vil springe over. **Gem valgte** gemmer dem samlet i figurens garderobe med den valgte plads og alle de valgte kategorier. En tom prompttekst bruger delens navn.
- **Døgnrytme → Rediger periode → Foreslå aktiviteter med AI**. Vælg 1–10 forslag (standard 5), og skriv fx »Find på hverdagsopgaver for en fyrpasser en blæsende morgen«. Dialogen viser figurens navn, titel og periodens navn og tid, hvis de er udfyldt. Vælg længde pr. aktivitet og sprog. Ret forslagene, fjern flueben ved dem du vil springe over, og tryk **Tilføj valgte**. Eksisterende aktiviteter beholder deres tekst og til/fra-valg. Du kan også bruge funktionen i standardperioden.
- **Mulige scenarier → Nyt scenarie → Udvid med AI**. Brug beskrivelsen som udgangspunkt, fx »På det gamle træbord ligger en bog«. Tilføj eventuelt en separat instruktion som »Renskriv teksten, og lad magien vise sig i bogens skygge«. Uden instruktion uddyber modellen den eksisterende tekst. Du kan også begynde med en tom beskrivelse og kun give en instruktion. Sammenlign udkastet med originalen, ret det, og vælg **Brug beskrivelsen**. Du får en advarsel, hvis modellen har udeladt variabler som `{{USER_NAME}}`. Funktionen findes også ved redigering.

Længden er vejledende. **Følg teksten** bruger sproget i originalen eller instruktionen. Du kan vælge dansk eller engelsk uanset sproget i adminfladen. **Ret instruktioner** lader dig prøve igen. I garderoben gemmer du direkte fra gennemgangen. For de øvrige skriveopgaver gemmer du i den oprindelige formular.

Skrivehjælpen sender det viste grundlag, dine instruktioner og skriveindstillinger til den valgte model via Open WebUI. Ved skrivehjælp til figurens baggrund og ved billedprompter med figur får modellen hele den faste systemprompt. Skrivehjælpen sender ingen aktivitetslister eller samtalehistorik. Vælg en lokal model, hvis teksten skal blive på dit eget netværk. Opdatér [scenariefilteret til 0.8.0](open-webui/scenario_filter.py) og eventuelt [Mem0-filteret til 1.5.4](open-webui/mem0_filter.py) i Open WebUI. Begge genkender `{{SCENEBOOK_WRITING}}` i [kaldets variabler](https://github.com/open-webui/open-webui/blob/v0.14.1/backend/open_webui/main.py#L1182-L1206) og springer skrivehjælpen over. Andre installerede filtre kan stadig påvirke svaret.

Ved alle skriveopgaver beder skrivehjælpen [llama-server](https://github.com/ggml-org/llama.cpp/blob/master/tools/server/README.md) om at slå reasoning fra for det enkelte kald med `reasoning_effort: "none"` og `chat_template_kwargs.enable_thinking: false`. Almindelige chats og **Start scenarie** beholder modellens indstillinger. Under **Debug** kan du se den samlede tid for `POST /api/admin/open-webui/write`. Den inkluderer også ventetid på Open WebUI og eventuel indlæsning af modellen.

De to adminruter er `GET /api/admin/open-webui/models` og `POST /api/admin/open-webui/write`. I Open WebUI bruges kun `GET /api/models` og [`POST /api/chat/completions` uden chat-id og parent_id](https://github.com/open-webui/open-webui/blob/v0.14.1/backend/open_webui/main.py#L1138-L1165). Der oprettes ingen chat eller aktivt scenarie. Ved HTTP 403, 404 eller 405 fra modellisten kan du indtaste model-id'et manuelt.

### Lav portrætter, bannere og galleribilleder med ComfyUI

1. Åbn **Indstillinger → ComfyUI → Forbindelse**. Angiv ComfyUI-serverens grundadresse, fx `http://comfyui:8188`. Adressen skal kunne nås fra Scenebogens server. I en separat Podman-container peger `localhost` som regel på selve containeren. Brug en lokal ComfyUI-server, som kan modtage kald uden API-nøgle.
2. Vælg den Open WebUI-model, der skal skrive den engelske billedprompt. Du kan også indtaste model-id'et direkte. Brug en lokal model, hvis beskrivelserne skal blive på dit eget netværk.
3. Eksportér dit workflow i **API-format** fra ComfyUI, og vælg JSON-filen på højst 2 MB. Den skal indeholde noder med `class_type` og `inputs`. Brug kun workflows, du har tillid til. Modeller og eventuelle ekstra noder skal være installeret i ComfyUI.
4. Kontrollér forslagene, eller skriv node-id'erne fra dit eget workflow. Vælg **Gem forbindelse**. Scenebogen kontrollerer felterne lokalt. Først når du genererer et billede, sender den workflowet til ComfyUI.

| Felt | Eksempel | Betydning |
| --- | --- | --- |
| Node-id for positiv prompt | `6` | Den node, der indeholder selve promptteksten, fx `CLIPTextEncode`. Hvis teksten kommer fra en anden node, vælg den node, der indeholder teksten. |
| Feltnavn | `text` | Feltet i `inputs` erstattes. Skriv fx `oil painting, {{PROMPT}}` i workflowet for at beholde en fast stil omkring prompten. |
| Node-id for billedoutput | `9` | Fx en `SaveImage`- eller `PreviewImage`-node. Ved flere billeder bruges det første fra noden. Et tomt felt foretrækker det første gemte billede frem for en forhåndsvisning. |
| Node-id for seed | `3` | Med **Brug et nyt seed til hvert billede** ændres numeriske `seed` og `noise_seed` på den valgte node. Uden id gælder det alle noder med disse felter. Slå valget fra for at bevare workflowets seeds. |

Åbn **Profil → Rediger figur → AI-billede**. Den valgte skrivemodel får figurens navn, den aktuelle systemprompt fra formularen og figurens udseende. I **Mulige scenarier** bruges navn og scenariebeskrivelse. Vælg eventuelt en figur under **Medtag figurens prompt** for også at medtage figurens systemprompt og udseende. Standardvalget er **Ingen figur**.

Når der er en beskrivelse og en model, skriver Open WebUI automatisk en engelsk billedprompt uden at oprette en chat. Scenebogen sætter prompten ind i workflowet og sender det til [ComfyUI-serverens API](https://docs.comfy.org/development/comfyui-server/comms_routes). Billedets format og opløsning styres i workflowet. Lukker du vinduet, stopper Scenebogen med at vente. Et job i ComfyUI kan stadig køre færdigt.

- Ret teksten og tryk **Generér igen** for at sende den direkte til ComfyUI. **Skriv ny fra beskrivelsen** beder skrivemodellen om en ny prompt. Uden Open WebUI kan du selv skrive en engelsk prompt og trykke **Generér**.
- Vælg **Portræt** eller **Banner** og tryk **Brug billede**. Flyt og zoom i beskæringen, og gem derefter figuren eller scenariet.
- Vælg **Galleri · hele billedet** på et scenarie for at bevare hele motivet i den oprindelige opløsning. Du kan også bruge **Tilføj billede** med en lokal PNG, JPG eller WebP. Browseren gemmer en PNG uden workflowmetadata. Grænsen er 24 MB, 24 megapixel og 8192 pixel pr. side.
- Klik på et galleribillede for at se det, beskære en kopi til portræt eller banner eller slette det efter bekræftelse. I et eksisterende scenarie gælder ændringer i galleriet med det samme. I et nyt scenarie gemmes billederne først ved oprettelsen. Sletning fra galleriet påvirker hverken beskårne kopier eller filer i ComfyUI.

### Start en chat fra Scenebogen

1. I **Indstillinger → Open WebUI → Forbindelse** angiver du serverens grundadresse, fx `http://localhost:3000`, og en personlig API-nøgle fra Open WebUI uden `Bearer`. Brug en adresse, som både Scenebogen og din browser kan nå. Brug HTTPS over netværket. Lad filter-id stå tomt med [standardfilteret](open-webui/scenario_filter.py). Filteret skal være aktivt globalt eller på den valgte model. Et filter med en særskilt tænd/sluk-knap i chatten kan kræve sit [funktions-id](https://github.com/open-webui/open-webui/blob/v0.14.1/backend/open_webui/utils/filter.py#L60-L75).
2. Vælg **Gem forbindelse**. Indstillingen gælder for hele Scenebogen. Alle med administratoradgang kan starte chats på API-nøglens konto. Skifter du adresse, skal du indtaste nøglen igen. **Afbryd forbindelse** fjerner de lokale forbindelsesoplysninger. Chats i Open WebUI bevares.
3. Vælg ▶ ved blyanten under **Mulige scenarier**. Når flere modeller kan starte, skal du vælge den ønskede figur og det præcise model-id. Bekræft med **Start scenarie**. Procenten ignoreres, også ved 0 %. Serveren tjekker ugedag, deltagere og tidsrum ved start. En model med fast kobling til netop denne skabelon følger de sædvanlige regler for faste koblinger. Et deaktiveret scenarie kan aldrig startes.
4. I **Prøv prompt** bruger **Start scenarie** prøvens dato og lokale klokkeslæt til både at finde de tilladte modeller og åbne den viste scene. Vælger du selv et scenarie, bliver det stående, når du skifter figur. Et tidsrum fra 20.00 til 11.00 tillader fx start kl. 10.40, også når klokken i virkeligheden er 14.46. Kl. 11.00 er tidsrummet slut. Prøvens lodtrækning bruges til aktivitet, tøj og frisure. Åbningen bruger de sædvanlige vejrindstillinger og API-nøglens ejers profil. Prøvetiden gælder i første besked, også for tidsvariablerne. Senere beskeder følger den almindelige tid. Oprettelse, seneste aktivitet og automatisk arkivering følger altid det rigtige ur.
5. Vælg **Åbn chatten i Open WebUI** for at fortsætte. Log ind med samme konto som API-nøglen. Har du fået et chat-id, men ingen bekræftelse på første svar, så tjek chatten og **Debug → Promptkald**, før du starter igen. Scenebogen gentager ikke automatisk et kald, der kan have oprettet en chat.

Scenebogen kontrollerer model-id’er mod den liste, som API-nøglens konto har adgang til, både når du åbner startvinduet og lige før chatten oprettes. Viser Open WebUI fx navnet **Agnes** med id’et `agnes`, skal du bruge `agnes` under **Modeller**. `Agnes` og `agnes-kro` er andre id’er. Når navnet eller stavemåden giver ét oplagt forslag, vises det i startvinduet. Scenebogen ændrer aldrig en kobling automatisk.

Integrationen følger Open WebUI 0.14.1. Hvis nøglen er begrænset til udvalgte API-kald, skal den have adgang til nedenstående ruter. De to mapperuter bruges kun ved start i en mappe.

| Kald i Open WebUI | Formål |
| --- | --- |
| [GET `/api/models`](https://github.com/open-webui/open-webui/blob/v0.14.1/backend/open_webui/main.py#L808-L874) | Vis kun tilgængelige modeller med præcis samme id. Ved HTTP 403, 404 eller 405 kan du stadig starte uden værktøjer efter en advarsel. |
| [GET `/api/v1/folders/`](https://github.com/open-webui/open-webui/blob/v0.14.1/backend/open_webui/routers/folders.py#L119-L183) | Find en privat mappe til scenariet eller døgnrytmen. |
| [POST `/api/v1/folders/`](https://github.com/open-webui/open-webui/blob/v0.14.1/backend/open_webui/routers/folders.py#L272-L346) | Opret en mappe ved første brug, hvis den mangler. |
| [POST `/api/v1/chats/new`](https://github.com/open-webui/open-webui/blob/v0.14.1/backend/open_webui/routers/chats.py#L844-L882) | Opret chatten med titel, model og eventuelt `folder_id`. Scenebogen gemmer den valgte åbning under det returnerede chat-id inden første svar. |
| [POST `/api/chat/completions`](https://github.com/open-webui/open-webui/blob/v0.14.1/backend/open_webui/main.py#L1440-L1485) | Send en tom brugerbesked med eget id, svar-id og chat-id. Det eksisterende inlet henter figur og scene. |
| [GET `/api/v1/chats/{id}`](https://github.com/open-webui/open-webui/blob/v0.14.1/backend/open_webui/routers/chats.py#L1461-L1480) | Kontrollér, at den rigtige besked har et færdigt svar i historikken. Scenebogen beholder ingen kopi af svaret. |

Ved manuel start kan `/options` og `/start` få samme `localDate` (fx `2026-12-22`) og `localTime` (fx `10:40`) i katalogets tidszone. Felterne skal angives sammen. Prøvevinduet sender også `previewDraw`, et heltal fra 0, så åbningen bruger samme lodtrækning. Uden disse felter bruger serveren det aktuelle tidspunkt, som ved start fra scenarielisten og automatiske starter.

Til automatisering kan en administrator se tilgængelige modeller og det planlagte mappenavn (`folderName`) med `POST /api/admin/open-webui/options` og body `{"scenario":"fyret"}`. Start med `POST /api/admin/open-webui/start` og fx `{"scenario":"fyret","model":"agnes-fyr","character":"agnes"}`. Brug `"routineOnly":true` i stedet for `"scenario":"fyret"` for døgnrytmen. Kontrollér altid feltet `state` i svaret. Kun `started` betyder, at både svar og filterkald kunne bekræftes. Ved `models` kunne modellisten ikke hentes. Ved `model` mangler modellen eller dens basismodel. Ved disse fejl og ved `create`, `bind`, `complete`, `verify` eller `filter` følger chat-id og link med, hvis de kendes.

### Mapper til nye chats i Open WebUI

Under **Mulige scenarier → Rediger scenarie** kan du vælge **Brug en mappe med scenariets navn**. Valget er slået til på nye skabeloner i adminpanelet. Eksisterende skabeloner uden `useOpenWebUiFolder` beholder deres hidtidige adfærd. Startvinduet viser placeringen, før du bekræfter.

| Start fra Scenebogen | Placering |
| --- | --- |
| Skabelon med mappe slået til | En privat mappe med skabelonens navn, fx **Havnekroen**. Både Agnes og Birk kan have chats her. Mangler navnet, bruges scenarie-id'et. |
| Skabelon med mappe slået fra | Den almindelige chatliste i roden. |
| Døgnrytme uden skabelon | Den fælles private mappe **Scenebook** for alle figurer. |

Reglerne gælder for automatiske starter, start fra listen og fra **Prøv prompt**. Scenebogen flytter ingen tidligere chats. Opfølgninger fortsætter i den eksisterende chat, også hvis du selv har flyttet den. En chat, som du starter direkte i Open WebUI, beholder den placering, du valgte der.

Scenebogen slår navnet op på API-nøglens konto ved hver start. Den genbruger private mapper på øverste niveau uden at skelne mellem store og små bogstaver. Den ignorerer undermapper og mapper, som er delt med eller af kontoen. Mangler mappen, opretter Scenebogen den. Hvis du omdøber skabelonen, bruges det nye navn ved næste start. [Open WebUI kan bruge mappens egne instruktioner og filer](https://github.com/open-webui/open-webui/blob/v0.14.1/backend/open_webui/utils/middleware.py#L2475-L2498) i samtalen.

Hvis opslag eller oprettelse mislykkes (`folder`), oprettes der ingen chat i roden. Kontrollér kontoens mapperettigheder og API-nøglens adgang til `/api/v1/folders/`. Hvis Open WebUI har oprettet en chat uden at bekræfte den ønskede mappe (`placement`), stopper Scenebogen før første besked. Kontrollér i så fald den tomme chat, før du prøver igen.

### Brug modellens værktøjer i scenarier

1. Gå til **Modeller**, vælg fx `agnes` og slå **Brug værktøjer fra Open WebUI** til. Valget gælder for den enkelte kobling. Det er slået fra som standard, så eksisterende automatiske chats først får adgang, når du giver dem lov.
2. Vælg evt. **Medtag websøgning, selv når det ikke er standard**. Det svarer til at vælge websøgning i en ny chat, når modellen tillader det. Open WebUI [kontrollerer også serverindstillinger og kontoens rettigheder](https://github.com/open-webui/open-webui/blob/v0.14.1/backend/open_webui/utils/tools.py#L921-L929).
3. Tryk på **Opdatér værktøjer** for at se, hvilke id'er og funktioner Scenebogen vil sende. Knappen opretter ingen chat. Gem ændringerne.
4. Afprøv en manuel start, fx med en scene hvor Agnes skal undersøge dagens nyheder. Se efter `web_search` under **Funktioner** i modelvinduet og værktøjskaldet i Open WebUI. Modellen vælger selv, om den vil bruge værktøjet.

Scenebogen henter valgene igen ved hver manuel start, automatisk start og automatisk opfølgning. Det gælder også ved start fra **Prøv prompt**. Figurarket henter også værktøjerne, når det skriver sin billedprompt. Selve forhåndsvisningen, den almindelige skrivehjælp, billedprompter til portrætter, bannere og gallerier samt planlægningen af næste hændelse får ingen af disse tilvalg. I kataloget gemmes kun `useModelTools` og `enableWebSearch` på modelkoblingen. Hvis `GET /api/models` ikke er tilladt, standses en start med værktøjer før oprettelse af chatten.

Oversigten viser de valg, Scenebogen sender fra [modellens standardindstillinger](https://github.com/open-webui/open-webui/blob/v0.14.1/src/lib/components/chat/Chat.svelte#L1493-L1545). Det er værktøjer (`toolIds`), færdigheder (`skillIds`), tilvalgte filtre (`defaultFilterIds`) og understøttede standardfunktioner (`defaultFeatureIds` for web, billeder og video). Filter-id fra **Indstillinger** medtages én gang. Open WebUI håndterer selv [aktive globale og faste modelfiltre](https://github.com/open-webui/open-webui/blob/v0.14.1/backend/open_webui/utils/filter.py#L52-L75) og afgør, hvilke indbyggede værktøjer der er til rådighed. Personlige browservalg, terminaltilknytning og kodefortolkeren følger ikke med. [Open WebUIs egen automatik](https://github.com/open-webui/open-webui/blob/v0.14.1/backend/open_webui/utils/automations.py#L183-L214) udelader også kodefortolkeren, da der ikke er en aktiv browser til at køre Pyodide.

**Vær opmærksom på kontoen.** Værktøjer kan foretage handlinger med API-kontoens rettigheder, også ved automatiske opfølgninger. Når værktøjer er slået til, bruger Scenebogen en separat [session til indbyggede værktøjer](https://github.com/open-webui/open-webui/blob/v0.14.1/backend/open_webui/utils/middleware.py#L2282-L2286). Open WebUI [kører svaret i baggrunden](https://github.com/open-webui/open-webui/blob/v0.14.1/backend/open_webui/main.py#L1758-L1848). Scenebogen kontrollerer det samme svar i op til tre minutter uden at gensende beskeden. Ved `approval` skal du åbne chatten i Open WebUI og tage stilling til værktøjskaldet. En ubekræftet opfølgning ændrer ikke den gemte note eller ventetrinnet.

### Automatisk opfølgning og nye chats

Baggrundstjenesten kører i Scenebogens serverproces, også når adminpanelet er lukket. Brug én kørende server pr. datamappe. Automatikken er som udgangspunkt slået fra. Der kræves ingen cron-opgave. Brug samme Open WebUI-forbindelse og filter 0.8.0 som ved manuel start.

1. Åbn **Indstillinger → Scenarieautomatik**. Vælg **Interval** mellem runder, **Chance** for at køre og **Første ventetid** for hver chat. Standarderne er 5 minutter, 33 % og 15 minutter.
2. Slå **Tillad automatik i scenariet** til under **Mulige scenarier** for de skabeloner, der må deltage. Nye chats arver tilladelsen. Slår du den fra i skabelonen eller deaktiverer skabelonen, sættes opfølgning i dens chats på pause. For nye chats med døgnrytmen styrer **Tillad opfølgning på denne døgnrytme** startværdien.
3. Under **Aktive scenarier** kan du ændre **Tillad opfølgning i denne chat** enkeltvis. Ældre chats kræver et aktivt tilvalg. Både aktive og inaktive chats kan få opfølgninger, indtil [arkivfristen](#aktivitet-og-arkiv) er nået. En opfølgning, der allerede er i gang, får lov at afslutte. Kun et bekræftet svar fornyer fristerne.
4. Hvis Agnes også må starte en ny chat, skal du tillade det både under **Profil** og i de relevante perioder under **Døgnrytme**. Vil du kun høre fra hende på kroen, kan du fx vælge perioden 17–21 og sætte skabelonen for kroen til 100 % i dette tidsrum. Ved overlap bruges kun perioder med tilladelse. Standardperioden kan bruges i huller i døgnrytmen.
5. Under **Profil** kan du vælge en bestemt startmodel og skrive en kort instruktion til opfølgninger. Uden modelvalg foretrækkes modeller med frit scenarievalg. Et fast model-id kan kun bruges, hvis netop dets scenarie vinder lodtrækningen.
6. Slå automatikken til og gem. Åbn **Indstillinger** igen for at se sidste resultat og næste runde. Du kan også læse status via `GET /api/admin/automation`. For en hurtig prøve med en testchat kan du vælge 1 minut, 100 % og 1 minuts ventetid. Husk at ændre det igen.

Hver runde trækker først ét lod for hele serveren. Ved gevinst vælges højst én tilfældig deltagende chat, hvis ventetid er udløbet. Så længe der er deltagende chats, starter tjenesten ingen ny, heller ikke under ventetiden eller ved en fejl. Uden deltagende chats vælger den en egnet figur. En automatisk startet chat spærrer for endnu en automatisk start med samme figur, indtil scenariet arkiveres, eller opfølgningerne stopper automatisk. Almindelige chats uden opfølgning spærrer ikke.

Ved ny automatisk start tæller kun aktiverede skabeloner med tilladelse, en positiv chance og en gyldig deltager, ugedag og starttid i katalogets tidszone. Døgnrytmen får de resterende lodder op til 100. Over 100 fordeles lodderne forholdsmæssigt. Vinder døgnrytmen, trækkes derefter en [periode og aktivitet](#overlappende-perioder). Hvis ingen periode vinder, afsluttes runden uden en ny chat. Startreglerne gælder ikke igen midt i historien. Intervallet mellem runder kan være 1–1440 minutter, sandsynligheden 0–100 %. Nye runder venter på den foregående. En genstart af serveren starter intervallet forfra.

**Ventetid mellem ubesvarede opfølgninger**

Første ventetid kan være 1–180 minutter. Derefter bruger Scenebogen de trin i rækken 15, 30, 60 og 180 minutter, som er længere end den seneste ventetid. Under **Indstillinger** kan du se rækken, mens du skriver. Hvert trin er en ny minimumsventetid fra den seneste aktivitet. Lodtrækningen og intervallet mellem runder kan gøre pausen længere.

| Første ventetid | Pauser før hver opfølgning | Sidste opfølgning tidligst efter |
|---|---|---|
| 15 min. | 15 → 30 → 60 → 180 min. | 4 t. 45 min. |
| 20 min. | 20 → 30 → 60 → 180 min. | 4 t. 50 min. |
| 30 min. | 30 → 60 → 180 min. | 4 t. 30 min. |
| 180 min. | 180 min. | 3 t. |

- Når du skriver i en chat med opfølgning slået til, starter rækken forfra. Filteret identificerer en ny brugertur med `sceneMode` og `sceneTurnId`. Scenebogens egne tomme beskeder og gentagne kald for samme tur nulstiller ikke rækken. En gemt rettelse eller et almindeligt promptkald kan flytte seneste aktivitet, men beholder trinnet.
- Kun en bekræftet automatisk opfølgning fører til næste trin. Hver chat gemmer det senest gennemførte trin i `lastFollowUpWaitMinutes`. Det overlever en genstart. Ændrer du første ventetid, bruges den som minimum ved næste runde.
- Efter opfølgningen med 180 minutters ventetid slås **Tillad opfølgning i denne chat** fra. Historien er stadig åben, og du kan fortsætte med at skrive. Opfølgninger forbliver slået fra, indtil du selv slår dem til under **Aktive scenarier**. Så starter rækken forfra.
- Ved automatisk stop kan figuren igen trækkes til et nyt scenarie i en senere runde, hvis startreglerne tillader det. Den tidligere chat ligger fortsat i Scenebogen.

**Sådan fortsætter en chat**

- Scenebogen henter den aktuelle gren i Open WebUI. Den springer bl.a. igangværende svar, en ubesvaret brugerbesked og arkiverede chats over. Planlæggeren får de seneste to tekstbeskeder, hvis de findes, figurens systemprompt og udseende, scenen med noter, tidspunktet og eventuelt vejret. Vælger du en anden planlægningsmodel under Indstillinger, får den altså også disse oplysninger. Planlægningen bruger samme markør som skrivehjælpen, så Scenebogens og Mem0s filtre springer den over.
- Lige før afsendelse kontrolleres grenen, chataktiviteten og indstillingerne igen. Figurens oprindelige model får [en ny tur i den eksisterende chat](https://github.com/open-webui/open-webui/blob/v0.14.1/backend/open_webui/main.py#L1438-L1483) med en tom brugerbesked. Filteret indskyder den foreslåede udvikling. Open WebUI står for [hændelsen om det færdige svar](https://github.com/open-webui/open-webui/blob/v0.14.1/backend/open_webui/utils/middleware.py#L4296-L4328) og eventuelle notifikationer.
- Først når både filterkaldet og det gemte svar er bekræftet, gemmes udviklingen under **Seneste udvikling**. Næste automatiske afsnit erstatter det forrige. Manuelle noter bevares. Redigerer du noteteksten, bliver hele den redigerede tekst bevaret som manuel. Ved et afbrudt kald kan der være en tur i Open WebUI, selv om noten ikke blev gemt. Scenebogen gentager ikke afsendelsen i samme runde.

Katalogets valg gemmes i `automation` med `enabled`, `intervalMinutes`, `chance`, `waitMinutes` og eventuelt `plannerModel`. Figurer har `autoStart`, `autoStartModel` og `automationPrompt`, perioder har `autoStart` og `autoUpdate`, og skabeloner og chats har `autoUpdate`. Alle tilladelser er valgfrie og som standard slået fra.

### Rækkefølge ved brug af flere filtre

Med `system_prompt_position=first` (standard) placerer filteret figurens faste tekst først i den første systembesked. Hvis der ingen systembesked er, oprettes den øverst. Øvrig systemtekst, fx minder og værktøjsvejledninger, bevarer sin indbyrdes rækkefølge. Vælg `last` for placeringen fra version 0.5.0.

[Open WebUI kører filtre med lavest `priority` først](https://docs.openwebui.com/reference/plugins/filter/). Med standardindstillingerne kører Lokal Mem0 Memory først (`priority=0`) og Scenebogen bagefter (`priority=10`). Andre filtre kan efterfølgende ændre rækkefølgen. Kontrollér den færdige prompt hos modelserveren.

### Brug med Lokal Mem0 Memory

**Lokal Mem0 Memory 1.5.4** bruger den lokale Mem0-server 1.9.2. Opdatér først Mem0-serveren og erstat derefter koden i den eksisterende Mem0-funktion med [mem0_filter.py](open-webui/mem0_filter.py). Behold Scenebogen som en separat funktion. Kontrollér `mem0_api_url` under **Valves**.

- `search_timeout` er filterets ventetid ved søgning. Sæt den til 30 sekunder, hvis Open WebUI har bevaret den gamle værdi på 6. Mem0s containerindstilling `MEM0_RELEVANCE_TIMEOUT_SECONDS` giver 4B-modellen 20 sekunder som standard. Ved en højere værdi bør filteret have ca. 10 sekunder ekstra til den øvrige søgning.

- `read_only_models` indeholder Open WebUI-id'er adskilt af kommaer, fx `service-model-med-websearch,kodeassistent`. Disse kan hente minder og springer lagring over.
- `save_models` indeholder llama-swap-id'er i prioriteret rækkefølge, fx `gemma4,qwen3.6`. Første indlæste og klare model får udtrækket. Med et tomt felt eller uden et match bruges den sædvanlige model via Olla.
- `save_llama_swap_url` vælger en direkte adresse fra Mem0-serverens `MEM0_SAVE_LLAMA_SWAP_URLS`. Tomt vælger første adresse. Tilføj den betroede adresse i Mem0s Quadlet, før du bruger funktionen. 4B-relevanskontrollen ved søgning er uændret.
- `save_llama_swap_timeout` giver som standard den store model 45 sekunder til at svare. Ved aktivt modelvalg venter filteret denne tid plus fem sekunder og den normale `save_timeout`, så der er tid til 4B ved fejl. Mem0-server 1.9.1 beder kun om at slå reasoning fra ved det direkte kald, der udleder minder.

Filteret sender Open WebUIs model-id ved både søgning og lagring. Alle samtaler med samme bruger og model kan genfinde de samme minder på tværs af scenarier. Manuelle minder er fælles for brugerens modeller. Gamle chatminder uden model-id er kun synlige i Mem0s adminpanel, indtil du knytter dem til en model med blyanten. Mangler et model-id i Open WebUI, springer filteret Mem0-kaldet over. Det bruger kun søgeresultater fra en server, der bekræfter modellens id.

Med `context_position=user` i begge filtre får modellen beskederne i denne rækkefølge.

1. Systembeskeden med figurens faste tekst og eventuelle værktøjsvejledninger.
2. Den tidligere samtale.
3. Seneste brugerbesked, efterfulgt af `<mem0_recalled_memories>` ved relevante fund og `<scene>` når Scenebogen sender en scene eller ændring.

Mem0-filteret arbejder på en kopi af beskederne. Det udelader sine egne afsnit og Scenebogens afsluttende `<scene>`-blok fra både søgning og automatisk lagring. En scene på egne linjer helt sidst i beskeden regnes som genereret kontekst. Ved en ren billedbesked springes begge kald over. Sæt `context_position=system` i Mem0-filteret for at bruge placeringen fra 1.2.0.

[llama-server kan genbruge den fælles begyndelse af prompten](https://github.com/ggml-org/llama.cpp/blob/master/tools/server/README.md#post-completion-given-a-prompt-it-returns-the-predicted-completion). Når minder skifter, kan den faste tekst og den uændrede del af samtalen derfor stadig genbruges.

### Hvornår får modellen scenen?

Under **Valves → scene_mode** styrer `changes` (standard) og `always`, hvor ofte filteret indsætter `<scene>`. Opdatér både serveren og filteret. I en eksisterende chat får hver model hele den gemte scene første gang efter opdateringen. Tjek derfor gerne påklædning og noter under **Aktive scenarier** først.

Med `changes` kan du følge forløbet i **Debug** under hvert promptkald.

| Status | Hvad modellen får ud over systemprompten |
| --- | --- |
| Hele scenen | Åbningen, de gemte detaljer og eventuelle noter. |
| Kun sceneændringer | Ændret scenetekst, påklædning, frisure, kalendertekst eller note. En tømt plads vises fx som »Ring 1 · tom«. |
| Ingen sceneændringer | Ingen `<scene>`-blok. Den seneste brugerbesked er urørt. |

Hvis Agnes låner dig sin ring i samtalen, ved serveren det fortsat kun, hvis du opdaterer hendes tøj. Ændrer du senere hendes frakke, får hun kun oplysninger om overkroppen. Titel, klokkeslæt og profilvariabler udløser i sig selv ingen sceneopdatering. En ændret kalendertekst gør. Serveren sammenligner den aktive kopi med den sidst klargjorte version for samme chat og model. Det virker også efter en genstart.

[Open WebUI 0.14.1 gemmer den oprindelige brugerbesked](https://github.com/open-webui/open-webui/blob/v0.14.1/backend/open_webui/main.py#L1302-L1358). Filteret ændrer kun kopien til modellen. Selvom chatten bevarer første besked, kan modellen derfor miste detaljer fra åbningen, som aldrig blev nævnt i samtalen. Hvis du har brug for at genindlæse hele den aktuelle scene, kan du vælge `always` og skifte tilbage til `changes` efter én besked. Indstillingen gælder alle chats med filteret. Midlertidige chats uden gemt id får altid hele scenen.

### Open WebUI-variabler

Skriv variablerne direkte i systemprompten, scenariets beskrivelse, aktiviteter, tøjbeskrivelser, vejrregler eller **Seneste udvikling**. Prøv eksempelvis følgende i et scenarie.

> På brevet står der »Til {{USER_NAME}} i {{USER_LOCATION}}«. Det er {{CURRENT_WEEKDAY}}, og klokken er {{CURRENT_TIME}}.

Under **Prøv prompt → Open WebUI-variabler** kan du indtaste en prøveprofil og skifte dato. Prøven opretter ingen chat. Værdierne nulstilles, når du åbner prøven igen.

| Variabel | Værdi |
| --- | --- |
| `{{USER_NAME}}`, `{{USER_GENDER}}`, `{{USER_BIRTH_DATE}}` | Navn, køn og fødselsdato fra Open WebUI. |
| `{{USER_AGE}}` | Medsendt alder eller hele år beregnet ud fra fødselsdatoen og den aktuelle dato. |
| `{{USER_LOCATION}}` | Den placering, chatten deler. Filteret slår ingen position op. |
| `{{CURRENT_WEEKDAY}}`, `{{CURRENT_DATETIME}}` | Ugedag og tidspunkt, fx `Friday` og `2026-12-18 13:41:07`. |
| `{{CURRENT_DATE}}`, `{{CURRENT_TIME}}`, `{{CURRENT_TIMEZONE}}` | Dato, klokkeslæt og tidszone. |

Filteret bruger [chattens variabler i Open WebUI 0.14.1](https://github.com/open-webui/open-webui/blob/v0.14.1/src/lib/utils/index.ts#L1376-L1387) og supplerer navn, køn og fødselsdato fra [brugerprofilen](https://github.com/open-webui/open-webui/blob/v0.14.1/backend/open_webui/models/users.py#L204-L216). Manglende brugeroplysninger vises som `Unknown`. Hvis chatten ikke sender tidspunktet, bruger serveren katalogets tidszone og eventuelle prøvevalg. Valg af døgnrytme og scenarie følger fortsat serverens indstillinger.

Serveren udfylder kun `systemPrompt` og `context` i svaret, én gang pr. kald. En aktiv chat beholder skabelonen og den oprindelige aktivitet, også når alder eller klokkeslæt skifter. Du kan ændre teksten i en eksisterende kopi under **Aktive scenarier**. Ukendte variabelnavne bliver stående. Skal modellen se det aktuelle tidspunkt ved **hver** besked, så brug en tidsvariabel i systemprompten eller vælg `scene_mode=always` med variablen i scenen.

**Deling af profiloplysninger.** Som standard sender filteret de tilgængelige felter i tabellen ved hvert opslag, også før serveren ved, om modellen er kendt. Begræns eventuelt **Valves → model_ids** ved brug af **Global**. Slå **send_user_variables** fra for at begrænse promptvariablerne til tidsoplysninger. Filteret sender fortsat model-id og for gemte chats også chat-id, scenevalg og eventuelt besked-id. Brug HTTPS over netværket. Serveren gemmer hverken profilvariabler i aktive scenarier eller i Debug. Modellen ser de værdier, du bruger i teksten.

### Kontrollér forbindelsen med Debug

Åbn **Debug → Promptkald** i Scenebogen og send en almindelig besked i Open WebUI. Visningen opdateres hvert andet sekund. Hver række viser tidspunkt, metode, sti, HTTP-status og svartid. Ved kald til `POST /api/prompt` kan du også se og kopiere de modtagne model- og chat-id'er. Du kan søge efter en del af et id, vælge **Fejl** eller sætte visningen på pause, mens serveren fortsat registrerer kald.

| Hvad ser du? | Hvad betyder det? |
| --- | --- |
| `POST /api/admin/open-webui/start` | Se model-id, eventuelt chat-id og resultatet fra Open WebUI under **Alle kald**. **Fejl** viser også mislykkede starter, selv når Scenebogens eget HTTP-svar er 200. Kun de faktiske inlet-kald vises under **Promptkald**. |
| HTTP 400 og `Error processing chat metadata: Model not found` | [Open WebUI kontrollerer modellen og dens basismodel før filteret](https://github.com/open-webui/open-webui/blob/v0.14.1/backend/open_webui/main.py#L1077-L1137). Kontrollér det præcise id under **Modeller**. Hvis id’et findes, skal du også tjekke basismodellen og API-nøglens adgang i Open WebUI. |
| `POST /api/command` | I **Alle kald** kan du se model-id, chat-id og resultatkode. Kommandoen bruger sin egen rute. `/help` kræver intet serverkald. |
| Intet nyt promptkald | Se under **Alle kald** efter en forkert sti. Kontrollér, at filteret er aktivt på modellen, og at `api_url` kan nås fra Open WebUI-serveren. **Prøv prompt** bruger sit eget admin-endepunkt. |
| 200 | Serveren har dannet en prompt. Under model-id'et kan du se, hvilken figur og hvilket scenarie der blev valgt. |
| **Filter 0.8.0** og chat-id | Ved 200 kan du sammenligne id'et med delen efter `/c/` i Open WebUI. Tryk **Opdatér** under **Aktive scenarier**. Næste besked i samme chat bør genbruge kopien. |
| **Midlertidig chat** | Filteret genkendte en midlertidig samtale. Der gemmes ingen scenariekopi. |
| **Intet id fra Open WebUI** | Ingen af filterets kilder gav et chat-id. Kontrollér, om samtalen er gemt, og send endnu en besked i den samme chat. |
| **Ikke sendt** | Kaldet havde intet chat-id og ingen kildeangivelse. Ved et filterkald bør du kontrollere, at både serveren og den installerede Function er opdateret. |
| 401 | Kaldet nåede frem, men blev afvist. Kontrollér filterets `api_key` og serverens `Scenario__ApiKey`. |
| 404 og **Ukendt model** | Vælg **Tilknyt model**. Formularen har allerede det id, som filteret sendte. Vælg figur og scenarie, gem og send en ny besked. |
| 422 | Det ønskede scenarie er slået fra eller utilgængeligt. Kontrollér ugedage, mærkedage, deltagere og tider under **Mulige scenarier**. |

Kun administratorer kan læse og tømme loggen. Den indeholder de seneste 200 indgående HTTP-kald i hukommelsen, herunder adminfiler og fejlslagne kald. Loggens egne forespørgsler udelades. Fra filterets HTTP-headere vises kun et gyldigt versionsnummer og en kendt kode for chat-id'ets kilde eller fravær. API-nøgler, forespørgselsparametre fra URL'en, samtaletekst og promptindhold udelades. Tekstfelter over 512 tegn afkortes. En genstart eller **Tøm log** rydder loggen uden at påvirke aktive scenarier.

### Adgang fra en anden maskine

`ScenarioServer.http` angiver, hvor testklienten sender sine kald hen. [Program.cs](ScenarioServer/Program.cs) starter som standard serveren på `127.0.0.1:5188`. Du kan vælge andre lytteadresser med [Kestrels `--urls` eller `ASPNETCORE_URLS`](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/servers/kestrel/endpoints?view=aspnetcore-10.0#specify-endpoints-with-urls).

1. Find serverens IPv4-adresse på det lokale netværk med `ipconfig`. Erstat `192.168.1.20` i eksemplet med den adresse. Med to adresser kan du stadig bruge `127.0.0.1` lokalt. `0.0.0.0` får serveren til at lytte på alle IPv4-adresser, inklusive eventuelle VPN-adaptere. Klienter skal bruge serverens konkrete adresse.
2. I [Rider](https://www.jetbrains.com/help/rider/Run_Debug_Configuration_dotNet_Project.html) åbner du **Run → Edit Configurations → ScenarioServer**. Sæt **Program arguments** til `--urls "http://127.0.0.1:5188;http://192.168.1.20:5188"`. Under **Environment variables** sætter du `Scenario__ApiKey` til en lang, tilfældig nøgle. Lad `Scenario__AdminKey` stå tom for at holde administrationen lokal. Genstart serveren, og se efter begge adresser i konsollen.
3. Åbn `http://192.168.1.20:5188/health` på den anden maskine. `{"status":"ok"}` viser, at den kan nå serveren. Hvis det kun virker lokalt, skal du kontrollere netværksprofil og firewall. På et betroet privat net kan du [begrænse en indgående regel](https://learn.microsoft.com/en-us/windows/security/operating-system-security/network-security/windows-firewall/rules) til TCP 5188, den private profil og Open WebUI-maskinens IP-adresse.
4. I Open WebUI-filterets **Valves** sætter du `api_url` til `http://192.168.1.20:5188/api/prompt` og `api_key` til værdien af `Scenario__ApiKey`. Med nøglen aktiveret kræver lokale promptkald også headeren `X-Api-Key`. Brug kun HTTP til test på et betroet net. Brug HTTPS til nøgler og data over netværket.

Du kan også starte fra løsningsmappen i PowerShell 7. Indtast samme nøgle, som du bruger i filteret. Miljøvariabler i terminalen gælder for programmer startet fra den terminal.

```powershell
$env:Scenario__ApiKey = Read-Host 'API-nøgle til Open WebUI' -MaskInput
dotnet run --project .\ScenarioServer -- --urls "http://127.0.0.1:5188;http://192.168.1.20:5188"
```

### Hvis Open WebUI kører i Docker

`127.0.0.1` inde i en container peger på containeren selv. På [Docker Desktop](https://docs.docker.com/desktop/features/networking/) kan du bruge `http://host.docker.internal:5188/api/prompt`, hvis serveren lytter på en adresse, containeren kan nå. Som standard lytter API'et kun lokalt. Ved direkte adgang fra en anden adresse kræver prompt-endepunktet en nøgle.

Angiv `Scenario__ApiKey` som miljøvariabel før start, og angiv samme værdi i filterets `api_key`. Når nøglen er sat, kræver alle promptkald headeren `X-Api-Key`, også lokale kald. Brug `--urls` til at vælge en tilgængelig værtsadresse. Begræns adgangen til dit private net, og brug HTTPS på tværs af netværk. Hvis en lokal reverse proxy videresender trafik, skal du også slå nøglen til. `GET /health` er åben og returnerer kun serverstatus.

## Sådan får hver chat sin egen historie

Ved første kald med et nyt `chatId` og en automatisk model kontrollerer serveren **først figur, ugedag og lokal starttid**. Kun tilkoblede scenarier, hvor figuren er deltager og tidspunktet ligger i figurens tidsrum, får lodder. Starttidspunktet er med, sluttidspunktet er udeladt. Intervallet kan gå over midnat.

Sådan kan Havnekroen være åben hele dagen for Birk og kun om aftenen for Agnes.

```json
{
  "name": "Havnekroen",
  "prompt": "Du er på kroen. Fra det store bord i hjørnet lyder der latter.",
  "chance": 100,
  "participants": {
    "birk": {},
    "agnes": { "from": "18:00", "to": "23:00" }
  }
}
```

Hvis kroen er eneste skabelon, kan Agnes arbejde i fyrtårnet som en del af sin døgnrytme kl. 17.59. Kl. 18.00 starter en ny chat på kroen. Fra kl. 23.00 gælder døgnrytmen igen. En chat, der allerede er i gang, fortsætter samme sted.

Angiv `chance` som et heltal fra 0 til 100 for hver skabelon. Hvert procentpoint giver ét lod. Døgnrytmen får de ledige lodder op til 100. Er der flere end 100 lodder, trækkes ét blandt dem alle. Fordelingen gælder for hver ny chat og er ingen garanti for et bestemt antal udfald i de næste 100 chats.

| Scenarier, der passer til figuren og tiden | Første scenarie | Andet scenarie | Døgnrytme |
| --- | ---: | ---: | ---: |
| Ingen | – | – | 100 % |
| Koncert 1 % | 1 % | – | 99 % |
| Kro 30 % og koncert 20 % | 30 % | 20 % | 50 % |
| Kro 100 % og koncert 100 % | 50 % | 50 % | 0 % |
| Kro 100 % og koncert 25 % | 80 % | 20 % | 0 % |

Ved **0 %** kan du stadig vælge scenariet direkte i en prøve, i et manuelt API-kald eller som fast modelbinding. Et fast modelvalg går som hidtil uden om både deltagerregler, starttider og lodtrækning. Brug en automatisk binding, når starttiderne skal gælde.

### Slå scenarier og aktiviteter fra

- Under **Mulige scenarier** kan du bruge kontakten ved **Chance (%)**. **Fra** stopper alle nye starter af scenariet og bevarer tekst, procent og deltagere. En fast model bruger figurens døgnrytme, hvis scenariet er slået fra eller ugedagen er udelukket. Et eksplicit API-valg af et utilgængeligt scenarie giver HTTP 422.
- Under **Døgnrytme** har hver aktivitet sin egen kontakt. Teksten bliver stående og kan redigeres. Kun aktiviteter, der er slået til, får lodder. Slår du alle fra, kan perioden stadig levere tøj, frisure og vejrregler. Perioder uden aktive tekster eller andre detaljer springes over.
- Ændringerne gælder fremtidige åbninger. En gemt chat beholder sin aktivitet, sit tøj og sin historie.

### Vælg ugedage

**Alle dage**, **Hverdage** og **Weekend** er genveje. Tryk på dagene enkeltvis for at tilpasse valget. Vælg mindst én dag. Valget gælder for alle deltagere i scenariet eller for hele perioden med aktiviteter og tøj. Du kan også vælge ugedage for standarden. Opret fx to perioder med samme klokkeslæt, én for hverdage og én for weekenden.

Vil du have Agnes på kroen fredag og lørdag aften, vælger du **fre** og **lør** og angiver hendes tidsrum. Ved et tidsrum fra kl. 18 til 02 gælder **startdagen**. Lørdag kl. 01 er derfor stadig med i fredagens vindue. Søndag kl. 01 hører til lørdagens vindue. Søndag kl. 02 er vinduet lukket. En deltager uden tidsrum følger kalenderdagen. Brug **Prøv prompt** med valgt dato og lokalt klokkeslæt for at se fordelingen.

I JSON bruger `weekdays` engelske ugedagsnavne med små bogstaver, fx `["friday", "saturday"]`. Uden feltet gælder alle dage. Et scenarie kan sættes på pause med `"enabled": false`. Hver aktivitet i `prompts` kan gemme sin egen indstilling.

```json
{
  "name": "Daglige gøremål",
  "from": "09:00",
  "to": "17:00",
  "weekdays": ["monday", "tuesday", "wednesday", "thursday", "friday"],
  "prompts": [
    { "text": "Du pudser lanternen.", "enabled": true },
    { "text": "Du venter på forsyningsbåden og spejder mod horisonten.", "enabled": false }
  ]
}
```

### Mærkedage

Åbn **Kalender** i sidemenuen. Vælg en dato og tryk **Ny mærkedag**, eller tryk på en dag i årslisten for at redigere den. Du kan tilføje flere på samme dato. Lad **Gentag hvert år** være slået til for en fødselsdag, og slå det fra for fx første dag i sommerferien i år. En årlig 29. februar falder kun i skudår. Kalenderen er fælles for alle brugere og figurer i kataloget. Fødselsdage tilføjes manuelt.

Udgangspunktet er [danske helligdage samt grundlovsdag, juleaften og nytårsaften](https://www.visitdenmark.dk/faq/helligdage). Serveren beregner de bevægelige helligdage lokalt ud fra påsken. Du kan redigere deres navn og note eller slå dem fra. En deaktiveret dag er synlig i kalenderen og udelades fra både lodtrækning og baggrund. Fjern konkrete henvisninger i perioder og skabeloner før sletning.

Under **Mærkedage** lige efter ugedagene på en periode, en standard eller en scenarieskabelon har du tre valg.

| Valg | Hvad sker der? |
| --- | --- |
| **Fra** (standard) | Kalenderen påvirker hverken udvælgelse eller prompt. |
| **Valgfri baggrund** | Figuren får navn, dato og eventuel note for mærkedage fra tre dage før til tre dage efter i dag. Den kan selv vælge at nævne dem. |
| **Kun på mærkedage** | Perioden eller scenariet kan kun vælges på selve dagen. Navn og note bliver en del af den gemte åbning. |

Fold **Vælg bestemte mærkedage** ud for at begrænse valget. Ingen afkrydsninger betyder alle aktiverede dage, også fremtidige tilføjelser. Vinder en skabelon, gælder dens egen kalenderindstilling. Periodens tøjregler virker som hidtil.

**Eksempel med Agnes**. Vælg **Kun på mærkedage**, markér kun **Juleaften** og skriv `Det er [mærkedagsnavn]. Du tænder lyset i fyrtårnet og ønsker {{USER_NAME}} god jul.` Brug `[mærkedagstekst]` til selv at placere noten. De engelske felter `{{SPECIAL_DAY_NAME}}` og `{{SPECIAL_DAY_TEXT}}` virker også. Uden felter indsættes oplysningerne automatisk. Afprøv den 23. og 24. december i **Prøv prompt**.

Mærkedage følger den aktuelle dato i Scenebogens tidszone, også efter midnat i et tidsrum med start dagen før. Ugedagen følger stadig tidsrummets start. De sædvanlige regler for deltagere, procent, tider og automatisk start gælder fortsat. Kalenderen giver ingen ekstra startforsøg. En manuel start eller fast model skal også opfylde mærkedagskravet.

I gemte chats følger **Valgfri baggrund** kalenderen, mens aktiviteten og resten af åbningen ligger fast. Med filterets `scene_mode = changes` sendes kun den ændrede kalendertekst ved næste besked, hvis intet andet er ændret. Når sidste dag glider ud, får figuren én kort besked om det. En åbning fra **Kun på mærkedage** beholder sin oprindelige mærkedag.

I `Data/catalog.json` er `specialDays` en samling med id, fx `{"sommer":{"name":"Sommerferie","date":"2027-06-26","annual":false,"text":"Skoleåret er slut."}}`. Uden feltet bruges de indbyggede dage. Ved første kalenderændring gemmer adminfladen hele kalenderen. På en periode eller skabelon betyder `"specialDays":{}` valgfri baggrund og `"specialDays":{"only":true,"ids":["sommer"]}` start kun på den valgte dag. Udelad feltet for at slå funktionen fra. `GET /api/admin/calendar?year=2027` viser dagene med beregnede datoer under samme adgangskontrol som kataloget.

### Den gemte åbning

Når døgnrytmen vinder, bliver den valgte aktivitet til **Udgangspunkt** i **Aktive scenarier**. Hvis der slet ingen aktivitet er, får modellen en neutral opfordring til at lade samtalen bestemme handlingen. Vinder en skabelon, erstatter dens tekst aktiviteten helt. Tøj følger i begge tilfælde periodens sædvanlige regler. En koncert kan fx lægge en overfrakke oven på trøjen fra døgnrytmen, uden at Agnes får besked på at læse i sengen under koncerten.

Serveren gemmer åbningen, deltagerne og de valgte detaljer om periode, aktivitet, påklædning og vejr. Starter du med Agnes kl. 17.59, beholder chatten eftermiddagens udgangspunkt, også når du fortsætter næste morgen. En ny chat får sine egne valg ud fra det nye starttidspunkt. Ændrer du skabelonen, døgnrytmen eller garderoben, gælder ændringerne fremtidige åbninger.

I den fulde scene får modellen den gemte åbning som baggrund under **[Scenens udgangspunkt]**. Den bliver bedt om at følge samtalens udvikling. Dine noter står sidst under **[Seneste udvikling]**. Ældre chatkopier uden gemte startdetaljer fortsætter med scenariet og eventuelle noter. Serveren tilføjer ingen ny aktivitet, påklædning eller vejrbeskrivelse til dem.

Skifter du model i samme chat, kan den oprindelige figur eller en anden deltager i kopien fortsætte. Andre deltagere får scenen, vejret og noterne. Kun den figur, der startede chatten, får sin aktivitet og påklædning med. Figurens personlighed hentes fortsat fra kataloget. Scenebogen læser ikke beskederne og skriver ikke automatisk resuméer.

## Filer og sikkerhedskopi

Tag sikkerhedskopi af **hele Data-mappen**. Du kan vælge et andet indeks med `Scenario__CatalogPath`. Mapperne nedenfor ligger ved siden af indekset.

- [Data/catalog.json](ScenarioServer/Data/catalog.json) indeholder tidszone, vejrindstillinger, modelkoblinger og to ordnede lister med id'er, `characters` og `scenarios`.
- [Data/characters/agnes.json](ScenarioServer/Data/characters/agnes.json) indeholder Agnes' profil, døgnrytme, garderobe og tøjsæt. Hver figur har sin egen fil.
- [Data/scenarios/fyret.json](ScenarioServer/Data/scenarios/fyret.json) indeholder én scenarieskabelon med deltagere, tøjvalg og vejrregler.
- `Data/catalog.json.state/chats/` indeholder én JSON-fil pr. åben chat med bl.a. chat-id, åbning, aktuel påklædning, dine noter, `createdAt`, `lastActivityAt` og `timeouts`. Feltet `timeouts` indeholder `inactiveAfterMinutes` og `archiveAfterInactiveMinutes` ligesom i kataloget. For ældre filer uden `lastActivityAt` bruges oprettelsestidspunktet indtil næste aktivitet. Afsluttede scenarier ligger i undermappen `archive/`. Hver afslutning får sit eget arkiv-id, så samme chat kan have flere afsluttede forløb.
- `Data/catalog.json.state/open-webui.dat` gemmer forbindelsen krypteret med ASP.NET Core Data Protection. API-nøglen returneres aldrig i admin-API'et. Hvis serveren flyttes eller mister adgang til sine Data Protection-nøgler, skal forbindelsen sættes op igen.
- `Data/catalog.json.state/comfyui.dat` gemmer ComfyUI-adressen, workflowet og nodevalgene med samme Data Protection-nøgler som forbindelsen til Open WebUI. Bevar nøglerne ved genstart og flytning.
- `Data/catalog.json.state/gallery/<scenarie-id>/` indeholder scenariets galleribilleder. Det faste id betyder, at du kan ændre titlen uden at flytte filer. Sletter du scenarieskabelonen, bevares mappen. Genbruger du id'et, vises billederne igen.
- `Data/catalog.json.state/images/` indeholder portrætter og bannere til figurer og scenarier. Fjernes et billede, bevares filen på disken, da andre profiler, scenarier og arkiverede kopier kan bruge samme billede.

Du kan redigere én fil direkte. Opretter du fx `characters/ida.json` manuelt, skal du også tilføje `"ida"` i listen `characters` i `catalog.json`. Filen indeholder selve figuren uden en omsluttende id-nøgle. Uregistrerede filer ignoreres. I adminfladen opdateres fil og indeks automatisk. Brug filvenlige id'er som `ida` eller `den-gamle-kro`. Id'er i samme mappe skal være forskellige, også når man ser bort fra store og små bogstaver. Model-id'er er fortsat præcise og kan fx være både `agnes` og `Agnes`.

Brug én serverproces pr. katalog. Ældre kataloger med alt i én fil kan stadig læses og redigeres i det oprindelige format. For at opdele et sådant katalog skal du stoppe serveren og køre følgende fra projektets rod med stien til filen.

```powershell
dotnet run --project .\ScenarioServer -- --split-catalog "C:\Scenebogen\Data\catalog.json"
```

Kommandoen gemmer en kopi i `catalog.json.state/backups/`, opretter filerne og skriver indekset til sidst. Den starter ingen webserver og lader allerede opdelte kataloger være. Admin-API'et og **Prøv prompt** bruger fortsat det samlede katalog med figurer og scenarier som objekter.

## Serveropdateringer og dataversioner

`dotnet publish` udelader projektets `Data`-mappe. Udgiv til en ny, tom programmappe, så gamle filer fra en tidligere udgivelse ikke følger med. Når du kører projektet lokalt, bruges stadig `ScenarioServer/Data/catalog.json` som standard.

Ved **første installation** kopierer du hele din `Data`-mappe én gang til en separat, vedvarende placering som `C:\Scenebogen\Data`. Sæt `Scenario__CatalogPath` i serverprocessens miljø til den fulde sti til indeksfilen. Brug en absolut sti, også hvis programmet starter fra en tjeneste. Giv serverkontoen læse- og skriveadgang til data og sikkerhedskopier.

**Ved hver opdatering** stopper du den gamle server, tager en separat kopi af hele datamappen og skifter kun programfilerne. Start den nye server med samme `Scenario__CatalogPath`. Den kontrollerer og opgraderer automatisk data før første forespørgsel. Kører du fra den nye udgivelsesmappe i PowerShell, kan du først afprøve opgraderingen og eventuelt gennemføre den separat.

```powershell
$env:Scenario__CatalogPath = 'C:\Scenebogen\Data\catalog.json'
dotnet .\ScenarioServer.dll --check-migrations $env:Scenario__CatalogPath
```

`--check-migrations` gennemgår filerne uden at skrive. Ved succes viser den antallet af filer for hver ældre version. Vil du gennemføre opgraderingen, før du starter webserveren, kan du køre følgende.

```powershell
dotnet .\ScenarioServer.dll --migrate $env:Scenario__CatalogPath
```

Begge kommandoer afslutter uden at starte webserveren. En fejlkode forskellig fra nul betyder, at du skal løse problemet, før du fortsætter. Start derefter som normalt med `dotnet .\ScenarioServer.dll`. En ny kørsel springer allerede opgraderede filer over.

### Hvad ændres på disken?

- Hver fysisk JSON-fil har sit eget heltal `"schema_version": 7`. En fil uden feltet starter på version 0. Det gælder indeks, registrerede figur- og scenariefiler samt aktive og arkiverede chats. Billeder, tidligere sikkerhedskopier og uregistrerede figur- og scenariefiler berøres ikke.
- Version 1 bevarer den valgte filopdeling. Gamle chats, der mangler `revision`, får et fast revisions-id til samtidig redigering. Gemte noter, åbninger og tøjvalg bevares. Filversionen er adskilt fra katalogets ETag og fra chatrevisionen. Den sendes ikke til modellen eller admin-API'et.
- Version 2 flytter tøjkategorier fra `"category": "fitness"` til `"categories": ["fitness"]` og gør hvert valg i `randomSlots` til en liste. [Migreringen](ScenarioServer/Migrations/V002ClothingCategories.cs) bevarer tøjet i aktive og arkiverede chats uden at trække lod igen.
- [Version 3](ScenarioServer/Migrations/V003ClothingLayers.cs) samler faste og tilfældige lag i `slots`. Hver gammel del bliver til ét lag, og hver tom plads i en chat bliver en tom liste. Aktive og arkiverede chats beholder deres oprindelige dele, også når de er slettet i garderoben. Klienter, som læser `slots`, skal nu håndtere lister. Open WebUI-filteret bruger kun promptteksten og kan fortsætte uændret.
- [Version 4](ScenarioServer/Migrations/V004ScenarioChance.cs) giver ældre skabeloner uden `chance` værdien 100. De bevarer dermed deres indbyrdes chancer. Gemte åbninger og eventuelle aktiviteter i eksisterende chats bevares. Vil du give plads til døgnrytmen, så sænk chancerne eller begræns starttiderne.
- [Version 5](ScenarioServer/Migrations/V005Activities.cs) giver teksterne i `prompts` hver sit objekt med `text` og `enabled`. Den korte form `"prompt": "En aktivitet"` og lister af tekststrenge virker stadig. Eksisterende aktiviteter og scenarier er slået til alle ugens dage, indtil du ændrer dem.
- [Version 6](ScenarioServer/Migrations/V006Hairstyles.cs) forbereder aktive og arkiverede chats til frisurer. Ældre samtaler fortsætter uden tildelt frisure. Figurernes eksisterende systemprompter bevares.
- [Version 7](ScenarioServer/Migrations/V007FollowUpWait.cs) sætter tidligere ventetider over 180 minutter ned til 180. Intervallet mellem runder bevares. Tidligere chats begynder på første ventetrin og beholder deres valg af opfølgning.
- Ved start afprøves alle manglende trin i rækkefølge i hukommelsen, og serveren validerer det samlede katalog og læser chatkopierne. Et ugyldigt eller for højt versionsnummer stopper opstarten, før der skrives. Undlad at sænke versionsnummeret manuelt.
- Før opgraderingen kopieres originalerne for alle berørte filer til én undermappe i `catalog.json.state/backups/migration-…/` med de samme relative stier som i `Data`. Stien vises i loggen. Ved fejl under installation eller genlæsning forsøger serveren at rulle de udførte filudskiftninger tilbage. Ændringer i flere filer er ikke én atomisk operation ved strømsvigt.

- Lægger du en ældre figur- eller scenariefil ind under drift, sker genindlæsning kun i hukommelsen. Ved næste gemning fra Scenebogen eller ved genstart tages en sikkerhedskopi, og filen opdateres.

### Gendannelse

Stop serveren. Skal du tilbage til den gamle programversion lige efter en opgradering, kan du kopiere indholdet af den relevante `migration-…`-mappe tilbage til datamappens rod og starte den tidligere programversion. Ved senere ændringer eller en afbrudt opgradering kan du i stedet gendanne den fulde kopi fra før opdateringen. Gem nyere data separat inden gendannelse. Der er ingen automatisk nedgradering.

### Tilføj en ny migrering som udvikler

1. Tilføj fx `Migrations/V007…cs` med `IDataMigration`, `Version => 7` og `Up(DocumentKind kind, JsonObject document)`. Følg [V005Activities.cs](ScenarioServer/Migrations/V005Activities.cs). Lad tidligere trin stå uændret.
2. Registrér trinnet sidst i `DataSchema.Current` i [DataSchema.cs](ScenarioServer/Migrations/DataSchema.cs). Hvert nummer skal følge direkte efter det foregående. Serveren sørger for versionsfeltet og filskrivning.
3. Håndtér indlejrede objekter i deres egen fil. En figur kan fx ligge i en separat figurfil eller inde i et samlet katalog. En scenarieskabelon kan også optræde som `scene` i en gemt chat. Bevar historiske data uafhængigt af det aktuelle katalog.
4. Tilføj tests i [MigrationTests.cs](ScenarioServer.Tests/MigrationTests.cs) for opgradering fra relevante tidligere versioner og gentaget kørsel. Prøv udgivelsen mod en kopi af data med `--check-migrations` og `--migrate`.

## Katalog og klokkeslæt

Serveren indlæser kataloget ved start og kontrollerer indekset og alle registrerede filer hvert andet sekund i baggrunden. Ved opstart skal alle filer være gyldige. Hvis en fil senere mangler eller indeholder ugyldig JSON, bevares sidste gyldige version i hukommelsen. Ret filen på disken og opdatér adminfladen.

- `models` forbinder et model- eller workflow-id med en `character`. Udelad `scenario` for automatisk valg. Et valgfrit `weather` låser vejret for modellen.
- Hver figurfil indeholder `systemPrompt`, `periods` og eventuelt `default`, `wardrobe` og `outfits`. Hver periode starter ved `from` og slutter lige før `to` i formatet `HH:mm`. En periode fra 22.00 til 06.00 går over midnat. To perioder kan have samme tider. Inden for én periode skal en angivet sluttid være forskellig fra starten.
- Uden `to` gælder perioden indtil næste forskellige starttid. To perioder med start kl. 09.00 og uden sluttid løber begge til kl. 12.00, hvis det er næste start. Findes kun én starttid, gælder en periode uden sluttid hele døgnet. Angiv en sluttid for at give plads til `default`.
- En periode og `default` kan have en liste `prompts` eller en enkelt `prompt`. Hver ny chat trækker en aktivitet, også når kun én periode gælder. Nattevagten følger startdatoen hen over midnat. Standarden følger kalenderdagen.
- `wardrobe` indeholder dele med navn, plads og valgfri beskrivelse. Hver plads i et sæts `slots` kan indeholde en liste med lag fra samme figurs garderobe. Pladserne er `head`, `body`, `legs`, `hands`, `ring1`, `ring2`, `underwear` og `shoes`.
- Hver scenariefil indeholder en `prompt`, en `chance` (standard 100) og eventuelle tekster pr. vejrkode. Et scenarie kan vælge tøj pr. figur med en regel i `clothing` eller en liste som `"outfits": { "agnes": ["arbejde", "aften"] }`.
- `timeZone` er som standard `Europe/Copenhagen`. Serveren tager højde for sommer- og vintertid.

### Overlappende perioder

Hver periode har en **Chance (%)** fra 0 til 100. Scenebogen trækker først perioden og derefter én af dens aktiverede aktiviteter. Antallet af aktiviteter påvirker derfor kun fordelingen inden for perioden. Den valgte periode leverer også tøj, frisure og eventuelle vejrregler. Vinder en scenarieskabelon, erstatter den aktivitet og vejrregler som hidtil.

| Perioder kl. 06–10 | Fisketur | Formiddagsvagt | Ingen vinder |
| --- | ---: | ---: | ---: |
| 2 % og 10 % | 2 % | 10 % | 88 % |
| 100 % og 100 % | 50 % | 50 % | 0 % |
| 100 % og 25 % | 80 % | 20 % | 0 % |

Ved manuel start bruges den gældende standard, hvis ingen periode vinder. Uden standard åbner chatten uden nogen fast aktivitet. Ved automatisk start fra døgnrytmen betyder et tomt udfald, at runden slutter uden at oprette en chat. Standardens **Autostart (%)** gælder kun uden for de planlagte perioder og kræver tilladelse til automatisk start. Automatikken trækker kun blandt perioder, der tillader automatisk start.

**Eksempel på sjældne besøg.** Er der én egnet figur uden scenarieskabeloner, ingen deltagende chats og 10 % chance for at køre en runde, giver en fisketur på 2 % samlet 0,2 % chance pr. runde i tidsrummet. Det svarer i gennemsnit til én fisketur pr. 500 sådanne runder.

Angiv **Lodder** fra 1 til 100 pr. aktivitet. 10 og 30 lodder giver 25 % og 75 % inden for perioden. Procenterne opdateres i formularen, også når du slår aktiviteter fra eller til. Aktiviteter fra skriveassistenten får samme startvægt som andre aktiviteter. Eksisterende filer uden `chance` eller `weight` får henholdsvis 100 % og 10 lodder. Det ændrer fordelingen ved overlap, hvis perioderne før havde forskelligt antal aktiviteter. Du kan se de beregnede periodechancer for en manuel chat under **Prøv prompt**.

I eksemplet nedenfor får Vagt og Indenfor hver halvdelen af chancen. Samlet er der 12,5 % chance for at ordne reb, 37,5 % for at pudse lanternen og 50 % for at sy. Agnes får tøjet fra vinderperioden.

```json
{
  "systemPrompt": "Du er Agnes, fyrmester på en lille ø.",
  "default": { "prompts": ["Du har fri.", "Du læser et brev."] },
  "periods": [
    {
      "name": "Vagt", "from": "09:00", "to": "12:00", "chance": 100,
      "prompts": [
        { "text": "Du ordner reb.", "weight": 10 },
        { "text": "Du pudser lanternen.", "weight": 30 }
      ],
      "outfits": ["vagt"]
    },
    {
      "name": "Indenfor", "from": "09:00", "to": "12:00", "chance": 100,
      "prompt": "Du sidder i lænestolen og syr en lap på dine bukser.",
      "outfits": ["hjemme"]
    }
  ],
  "wardrobe": {
    "frakke": { "slot": "body", "name": "en blå frakke" },
    "strik": { "slot": "body", "name": "en striktrøje" }
  },
  "outfits": {
    "vagt": { "name": "Vagttøj", "slots": { "body": ["frakke"] } },
    "hjemme": { "name": "Indetøj", "slots": { "body": ["strik"] } }
  }
}
```

En igangværende chat beholder sin åbning. Uden `chatId` følger prompt og figurstatus samme stabile valg for dagen, scenariet og de gældende perioder. Brug `GET /api/character/agnes?chatId=…` for at se det konkrete valg i en gemt chat.

Perioder med kun tøj kommer fortsat i spil, når ingen af perioderne med positiv chance har en aktiv aktivitet. Også her gælder periodernes egne chancer.

### Tøjkategorier

Åbn **Kategorier** under **Garderobe** eller **Tøjsæt**. Indendørs, Udendørs og Fitness er med fra start. Kategorierne er fælles for figurerne. Hver figur trækker kun fra sin egen garderobe. Du kan oprette og omdøbe kategorier uden at rette scenarierne. Før en kategori kan slettes, skal du fjerne dens tilknytninger.

Opret fx **Blå sweatpants** én gang og markér **Fitness**, **Indendørs** og **Udendørs**. Bukserne kan vælges i alle tre sammenhænge. Du kan også give hele tøjsæt flere kategorier. Sættets kategorier vælges uafhængigt af de enkelte deles kategorier.

I døgnrytmer, scenarier og på tilfældige pladser kan du markere flere kategorier. **Ét match er nok**. Hvert sæt eller hver del får ét lod, uanset hvor mange af de valgte kategorier det matcher. Vælger du fx **Tilfældigt tøjsæt** med **Indendørs**, **Fitness** og **Sommertøj**, trækker serveren ét sæt blandt alle sæt med mindst én af de tre kategorier.

| Valg i døgnrytmen eller scenariet | Hvad får Agnes ved en ny åbning? |
| --- | --- |
| **Bestemte sæt eller standard** | Markér ét sæt for at låse valget, eller flere for at trække lod mellem dem. Lad scenariets liste stå tom for at bruge døgnrytmen. |
| **Tilfældigt tøjsæt** → **Udendørs** | Ét navngivet sæt mærket Udendørs. Sættet kan selv have tilfældige pladser. Nye sæt med samme kategori kommer automatisk med. |
| **Tilfældige dele** → **Udendørs** | Én udendørsdel pr. plads med match. En plads uden egnede dele forbliver tom. |

**Medtag tøj uden kategori** er som standard slået fra, også for tidligere gemte regler. Slå det til for den enkelte periode eller scenariedeltager, hvis tøj uden kategori skal med i lodtrækningen. I et navngivet sæt kan du bestemme det for hvert tilfældigt lag. Skifter du kategori i formularen, nulstilles tilvalget. Du kan fx vælge Badetøj og lade hovedet være tomt, selv om der ligger en arbejdshjelm uden kategori i garderoben.

**Alle kategorier** (`["*"]`) står alene og giver adgang til alle sæt eller dele, også dem uden kategori. På selve tøjet betyder en tom liste eller udeladte kategorier **Uden kategori** (`Unset`). Under **Prøv prompt → Aktuel påklædning** kan du se de konkrete dele, når der er valgt tøj. En gemt chat beholder sine valgte dele.

Scenariets valg af grundpåklædning har forrang, når enten scenariet eller perioden bruger et tilfældigt valg fra en kategori. Er der to udfyldte lister med bestemte sæt, vælges kun blandt fælles sæt. Uden fælles sæt eller match i en kategori kan grundpåklædningen være tom. Ekstra lag lægges stadig på.

### Ekstra lag i døgnrytmer og scenarier

Vælg fx **Morgenuld** under **Grundpåklædning** og tilføj en overfrakke under **Ekstra lag → Tilføj lag**. Det samme virker med et tilfældigt grundsæt. Du kan tilføje enkelte beklædningsdele og hele tøjsæt i samme liste. Hvert ekstra sæt beholder rækkefølgen på sine egne lag og kan selv indeholde tilfældige dele.

Serveren vælger først grundpåklædningen. Derefter tilføjer den lagene fra den vindende periode eller standarden og til sidst lagene fra scenariet for den pågældende figur. Brug pilene til at ændre rækkefølgen i hver liste. Gentagelser er tilladt. Under **Prøv prompt → Aktuel påklædning** kan du se resultatet for hver plads.

Et eksempel på en periode med et tilfældigt indendørssæt og to ekstra lag følger her. Id'erne skal findes i figurens garderobe og tøjsæt.

```json
{
  "name": "Skovtur", "from": "12:00", "to": "13:00",
  "prompt": "Du går en tur i skoven.",
  "clothing": { "source": "outfits", "categories": ["indoor"] },
  "extraLayers": [{ "garment": "overfrakke" }, { "outfit": "regntoej" }]
}
```

I scenariet angives lagene pr. figur, fx `"extraLayers": { "agnes": [{ "garment": "stoevler" }] }`. I API-svaret beskriver `outfit` og `outfitName` fortsat grundsættet. De konkrete dele fra alle lag ligger i `slots`. En gemt chat beholder sit tøj, også hvis du senere ændrer en af listerne.

### Flere lag på samme plads

Lagene står fra inderst til yderst. I dette udsnit af en figurfil har Agnes en T-shirt inderst og en frakke yderst. Mellemlaget vælges blandt indendørsdele til overkroppen. Hovedbeklædningen kan både være en udendørshue og en kasket uden kategori. Kategori-id'er kommer fra `clothingCategories` i `Data/catalog.json`. Standardkategorierne er `indoor`, `outdoor` og `fitness`.

```json
{
  "wardrobe": {
    "tee": { "name": "en T-shirt", "slot": "body" },
    "strik": { "name": "en striktrøje", "slot": "body", "categories": ["indoor"] },
    "frakke": { "name": "en frakke", "slot": "body", "categories": ["outdoor"] },
    "hue": { "name": "en blå hue", "slot": "head", "categories": ["outdoor"] },
    "bukser": { "name": "Blå sweatpants", "slot": "legs", "categories": ["fitness", "indoor", "outdoor"] },
    "kasket": { "name": "en kasket", "slot": "head" }
  },
  "outfits": {
    "vagt": {
      "name": "Havnevagt",
      "categories": ["outdoor", "indoor"],
      "slots": {
        "body": ["tee", { "categories": ["indoor"] }, "frakke"],
        "head": [{ "categories": ["outdoor"], "includeUnset": true }],
        "legs": [{ "categories": ["fitness", "indoor"] }],
        "shoes": [{ "categories": ["*"] }]
      }
    }
  },
  "default": { "clothing": { "source": "outfits", "categories": ["indoor", "outdoor"] } }
}
```

Hvert fast lag er et id, og hvert tilfældigt lag har egne `categories` og eventuelt `includeUnset`. Et lag uden match springes over. De øvrige lag bliver siddende. Der er ingen fast grænse for antallet af lag, og et id må gentages. Vælger du **Tilfældige dele** direkte på en periode eller i et scenarie, får du fortsat én del pr. plads med match. Brug et navngivet sæt til flere lag.

I en scenariefil kan du vælge dele direkte for Agnes med `"clothing": { "agnes": { "source": "garments", "categories": ["fitness", "outdoor"], "includeUnset": true } }`. I en periode bruger du samme regel uden figurnøglen. Udelad `includeUnset` for kun at bruge de valgte kategorier. Vælg enten en regel eller en liste med bestemte sæt for samme figur i samme scenarie eller periode.

### API

`POST /api/prompt` kræver kun feltet `model`. Eksempel på en gemt chat med automatisk valg ved første kald.

```json
{ "model": "Agnes", "chatId": "30fe8449-8e87-43ef-92d9-0b5d4b57fd64" }
```

- Uden `chatId` oprettes ingen fil. For at undgå en ny lodtrækning for hver besked følger det automatiske valg et stabilt lod for figuren og den lokale dato. Deltagere og tidsrum kontrolleres fortsat ved hvert kald.
- `scenario` kan vælge en bestemt åbning, også ved 0 %. Ved oprettelse af en gemt chat med automatisk model skal åbningen være tilladt for figuren på det tidspunkt. Brug `"routineOnly": true` uden `scenario` for at vælge døgnrytmen direkte. En eksisterende kopis valg har forrang.
- En chat fra døgnrytmen har `"scenario": null` i promptsvar og figurstatus og `"scenarioId": null` under aktive scenarier. Den har sit eget chat-id, sin egen redigerbare åbning og samme registrering af tøj og ændringer som en chat fra en skabelon.
- `localDate` (f.eks. `2026-12-18`), `localTime` og `weather` styrer åbningen ved første kald med nyt `chatId`. Uden `chatId` og i **Prøv prompt** bruges de ved hvert kald.
- `variables` er valgfri. Brug fx `"variables": {"USER_NAME":"Louise","USER_BIRTH_DATE":"1990-12-19"}`. Nøgler med dobbelte klammer som `"{{USER_NAME}}"` virker også. Brug én linje på højst 512 tegn pr. værdi.
- Med `chatId` indeholder svaret `sceneRevision` (et fingeraftryk af det relevante sceneindhold inden variabeludfyldning) og `sceneUpdate` (`full`, `changes` eller `unchanged`). Ved `unchanged` er `context` en tom streng. Statusfelter som `slots` viser fortsat hele den gemte tilstand.
- Udelad `sceneMode` ved opslag fra fx Postman. Så får du hele scenen uden at forbruge filterets næste ændring. Med `"sceneMode":"changes"` registrerer serveren den klargjorte version for den pågældende chat og model. `"sceneMode":"always"` registrerer også versionen og returnerer altid hele scenen. **Prøv prompt** påvirker ingen leveringer.
- `sceneTurnId` er et valgfrit besked-id på højst 200 tegn. Brug et nyt id pr. brugertur og samme id ved genforsøg. Filteret foretrækker [brugerbeskedens id fra Open WebUI](https://github.com/open-webui/open-webui/blob/v0.14.1/backend/open_webui/main.py#L1194). Chatfilen gemmer fingeraftryk af id'et og den seneste ændrings udgangspunkt. Serveren registrerer opdateringen, når den klargør svaret. Den modtager ingen kvittering fra modellen. Hvis forbindelsen fejler, kan samme tur derfor bede om opdateringen igen med samme id.
- Svaret har felterne `systemPrompt`, `context`, `character`, `scenario`, `period`, `weather`, `outfit`, `outfitName` og `slots`. Kun `systemPrompt` og `context` går videre til sprogmodellen. Flere lag på samme plads vises i `context` som fx »Overkrop (inderst til yderst) · en T-shirt → en striktrøje → en vinterjakke«.
- Ukendt model eller scenarie giver HTTP 404. Ugyldig tid, ukendt vejrkode, tomt model-id eller et chat-id over 200 tegn giver HTTP 400. En figur uden adgang til en eksisterende chat giver HTTP 409. Et manuelt valg uden for figurens tilladte tidsrum på en automatisk binding giver HTTP 422 og opretter ingen chatkopi. Ved automatisk lodtrækning er døgnrytmen altid til rådighed, når ingen skabelon passer.

### Kommandoer via API

`POST /api/command` bruger samme `X-Api-Key` som `/api/prompt`. Beskyt nøglen, da den også giver adgang til at styre og arkivere scenarier. Brug en eksisterende chats id og præcis dens oprindelige model-id. Kommandoen opretter ingen ny scene. `/help` håndteres i filteret.

```json
{ "model": "Agnes", "chatId": "demo-agnes-1", "command": "/pause", "minutes": 120, "turnId": "turn-42" }
```

Brug kun `minutes` til `/pause`. Send et nyt `turnId` for hver brugerbesked og genbrug det ved genforsøg. Svaret indeholder `message`. Ugyldig kommando giver HTTP 400, manglende aktivt scenarie 404 og forkert model eller pause ved deaktiveret opfølgning 409.

### Figurstatus og aktuel påklædning

`GET /api/character/{id}` bruger figurens id og samme `X-Api-Key` som promptkald. Opslaget kræver ingen modelkobling og opretter ingen chat.

| Eksempel | Hvad du får |
| --- | --- |
| `GET /api/character/agnes` | Aktuel periode, aktivitet, vejr og påklædning ud fra døgnrytmen i katalogets tidszone. |
| `GET /api/character/agnes?scenario=fyret&localTime=13:41&localDate=2026-12-18` | Samme valg som ved en åbning i fyrtårnet på dette tidspunkt. Scenariet påvirker både lodtrækning og tilladte sæt. De tre parametre er valgfrie. |
| `GET /api/character/agnes?chatId=demo-agnes-1` | Den gemte chats åbningsperiode, aktivitet og vejr samt det tøj, Agnes har på nu i denne historie. |

`chatId` bruges alene. Ukendt figur, chat eller scenarie giver HTTP 404. En anden figur end den, der startede chatten, får HTTP 409. Uden en chat bruges serverens vejr uden eventuelle modelspecifikke valg. Status indeholder hverken systemprompt eller chatnoter.

Både status og promptkald returnerer det oprindelige sæts id i `outfit`, navnet i `outfitName` og alle otte aktuelle pladser i `slots`. Ved direkte valg af tilfældige dele er `outfit` og `outfitName` begge `null`. Hver valgt del har alle sine kategori-id'er i `categories`. Af hensyn til ældre klienter viser `category` fortsat den første kategori eller `null` for tøj uden kategori. Her er et udsnit efter at frakken er taget af.

```json
{
  "outfit": "vagt",
  "outfitName": "Kystvagt",
  "slots": {
    "head": [{ "id": "hue", "name": "Sømandshue", "description": "en mørkeblå sømandshue", "categories": ["outdoor"], "category": "outdoor" }],
    "body": [
      { "id": "tee", "name": "en T-shirt", "description": null, "categories": [], "category": null },
      { "id": "strik", "name": "en striktrøje", "description": null, "categories": ["indoor"], "category": "indoor" }
    ],
    "legs": [], "hands": [], "ring1": [], "ring2": [], "underwear": [], "shoes": []
  }
}
```

Ved chatstart kopieres de konkrete lag til `activeClothing`. Under **Aktive scenarier → Aktuel påklædning** kan du tilføje, flytte eller fjerne enkelte lag. Fjern fx frakken med krydset på dens række, og gem. Ændringen gælder kun den valgte chat. Næste prompt viser de tilbageværende lag i rækkefølge. Filteret udleder ikke tøjskift fra samtalen.

I en redigering via `POST /api/admin/active/{id}` kan du sammen med `revision`, `title`, `prompt` og `notes` sende `"slots": {"body":["tee","strik"]}`. En liste erstatter hele den valgte plads, `[]` tømmer den, og udeladte pladser bevares. Ældre redigeringer med et enkelt id eller `null` svarer til ét lag eller en tom liste.

### Valgfrit vejr

Åbn **Døgnrytme**, vælg en periode eller standarden for resten af døgnet, og fold **Vejrregler** ud under aktiviteterne. Du kan også gemme en periode med vejrregler alene. Udfyld de vejrtyper, figuren skal reagere på. Ved overlap bruges kun reglerne fra den valgte periode. Starter en scenarieskabelon, gælder dens egne vejrregler. Et tomt felt udelader vejrteksten.

**Prøv prompt** og filteret bruger samme vejrvalg på serveren. Prioriteten er vejret valgt i prøven eller API-kaldet, modellens faste vejr, livevejret og til sidst **Indstillinger → Reservevejr** (`fallbackWeather`). Uden koordinater foretager serveren ingen vejropslag. Prøven viser kilden eller årsagen til manglende vejr. En gemt chat beholder vejret fra åbningen.

I JSON kan du bruge `weather` på en periode, på `default` eller på en scenarieskabelon. Koderne er `clear`, `cloudy`, `fog`, `rain`, `snow` og `thunder`. Her er en periode med to mulige vejrreaktioner.

```json
{
  "name": "Formiddag",
  "from": "09:00",
  "to": "12:00",
  "prompt": "Du reparerer en gammel skibslanterne.",
  "weather": {
    "rain": "Du flytter værktøjet ind under halvtaget.",
    "fog": "Du lægger skruetrækkeren fra dig og lytter efter tågehornet."
  }
}
```

Åbn **Indstillinger → Vejr**, udfyld **Breddegrad** og **Længdegrad**, og vælg **Gem ændringer**. For København kan du eksempelvis bruge `55,68` og `12,57`. Felterne accepterer både komma og punktum. Breddegraden skal være fra −90 til 90 og længdegraden fra −180 til 180. Placeringen gælder for hele kataloget og kan ændres uden genstart. Ved flytning kasseres den gamle måling med det samme.

Koordinaterne gemmes i kataloget som `"weatherLocation": { "latitude": 55.68, "longitude": 12.57 }`. Vælg gerne en nærliggende by, hvis du deler kataloget med andre. Koordinaterne sendes til Open-Meteo og udelades fra prompten.

Ryd begge felter og gem for at slå livevejr fra. Hvis du har sat koordinater på serveren, bruger den dem igen, når felterne er tomme. Du kan fortsat angive disse standardværdier med miljøvariabler før start.

```powershell
$env:Weather__Latitude = '55.68'
$env:Weather__Longitude = '12.57'
dotnet run --project .\ScenarioServer
```

Serveren henter vejr fra [Open-Meteo](https://open-meteo.com/en/docs) ved start, ved ny placering og derefter hvert kvarter. Ved fejl prøver den igen efter et minut. Promptkald venter aldrig på vejrtjenesten. Efter en time uden en vellykket opdatering udelades livevejret.

## KV-cache og tid til første token

[Open WebUI kan samle systembeskeder i starten](https://github.com/open-webui/open-webui/blob/main/backend/open_webui/utils/misc.py). Derfor har filteret to valg under `context_position`.

| Valg | Placering | Betydning for genbrug af promptens begyndelse |
| --- | --- | --- |
| `user` (standard) | En afgrænset `<scene>`-blok sidst i en kopi af seneste brugerbesked | Et sceneskift påvirker kun slutningen. Når blokken forsvinder eller flytter sig ved næste tur, kan genbrug stoppe allerede ved den forrige blok. Scenen har brugerrollens prioritet. |
| `system` | Scenen står sidst i den første systembesked, når filteret er færdigt | Når sceneblokken tilføjes, ændres eller fjernes, ændres prompten før historikken. |

Filteret skriver ikke tilbage til chatdatabasen. Andre filtre, søgning og modelskabelonen kan stadig ændre den endelige prompt. Brug `system`, hvis scenereglerne skal stå i systemrollen.

Sammenlign de to valg med samme model og samtaleforløb. Mål både gentagne ture i samme chat og en tur lige efter en ændring af **Seneste udvikling**. Se på tid til første token og på antallet af genbrugte tokens, hvis motoren viser det. [vLLM beskriver eksempelvis kravene til prefix caching](https://docs.vllm.ai/en/stable/features/automatic_prefix_caching/). Ingen af placeringerne garanterer et cachehit.

## Test

```powershell
dotnet test ScenarioServer.slnx
uv run --no-project --with aiohttp --with pydantic --with requests python -m unittest discover -s open-webui -v
```

Python-testene kan også køres med `python -m unittest discover -s open-webui -v` i et miljø med `aiohttp`, `pydantic` og `requests`. Filtertestene bruger lokale testservere og kræver ingen kørende Mem0-server eller sprogmodel.
