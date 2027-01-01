import danish from './da.js';

const preference = 'scenebook.language';
export let locale;

function applyLanguage(lang) {
  locale = lang === 'da' ? 'da-DK' : 'en-GB';
  document.documentElement.lang = locale.slice(0, 2);
  document.title = t('Scenebook');
}

export function setLanguage(lang) {
  applyLanguage(lang);
  try {
    localStorage.setItem(preference, lang);
  } catch {
    /* Session-only when storage is disabled. */
  }
}

export function t(text, values) {
  const message = locale === 'da-DK' && Object.hasOwn(danish, text) ? danish[text] : text;
  return values ? message.replace(/\{(\w+)\}/g, (_, key) => values[key]) : message;
}

// Resolve shared labels at render time so switching language keeps the admin session open.
export function labels(entries) {
  const result = {};
  for (const [key, label] of Object.entries(entries))
    Object.defineProperty(result, key, { enumerable: true, get: () => t(label) });
  return result;
}

export function languagePicker() {
  return `<div class="languages" role="group" aria-label="${t('Language')}">
    <button type="button" lang="en" data-language="en" aria-pressed="${locale === 'en-GB'}">English</button>
    <button type="button" lang="da" data-language="da" aria-pressed="${locale === 'da-DK'}">Dansk</button>
  </div>`;
}

try {
  applyLanguage(localStorage.getItem(preference));
} catch {
  applyLanguage('en');
}

// The public API and the shared request log retain their original diagnostic strings.
const errors = {
  'Ukendt tøjliste.': 'Unknown clothing collection.',
  'Vælg en del eller hele listen.': 'Choose an item or the whole list.',
  'Tøjdelen eller sættet findes ikke.': 'The garment or outfit does not exist.',
  'Ingen dele matcher sættet.': 'No matching garments for this outfit.',
  'Billedkøen er fuld. Prøv igen senere.': 'The image queue is full. Try again later.',
  'Ukendt figur.': 'Unknown character.',
  'Ukendt chat.': 'Unknown chat.',
  'Chatten har ingen tøjstatus for denne figur.': 'This chat has no clothing data for this character.',
  'Påklædning eller udseende er ændret. Opdatér figurarket.': 'Clothing or appearance has changed. Refresh the character sheet.',
  'Tilslut Open WebUI og ComfyUI under Indstillinger.': 'Connect Open WebUI and ComfyUI in Settings.',
  'Vælg en model til figurarket.': 'Choose a model for the character sheet.',
  'Kunne ikke hente modellens værktøjer i Open WebUI.': 'Could not load the model’s tools from Open WebUI.',
  'Kunne ikke danne billedet. Kontrollér forbindelser og workflow.':
    'Could not create the image. Check the connections and workflow.',
  'Vælg mellem 1 minut og 365 dage for hver scenariefrist.': 'Choose between 1 minute and 365 days for each time limit.',
  'En valgt mærkedag findes ikke, er gentaget eller er stadig i brug.':
    'A special day is missing, selected twice or still in use. Remove its selection or disable it instead.',
  'Ugyldigt kalenderår.': 'Invalid calendar year.',
  'Vælg en ComfyUI-fil i API-format på højst 2 MB.': 'Choose a ComfyUI file in API format up to 2 MB.',
  'Ugyldigt workflow. Eksportér workflowet i API-format fra ComfyUI.':
    'Invalid workflow. Export the workflow from ComfyUI in API format.',
  'Vælg et node-id og et tekstfelt med en fast tekstværdi til den positive prompt.':
    'Choose a node ID and a literal text input for the positive prompt.',
  'Billednodens id findes ikke i workflowet.': 'The image output node ID is missing from this workflow.',
  'Vælg en node med et numerisk seed eller noise_seed.': 'Choose a node with a numeric seed or noise_seed.',
  'Angiv en HTTP- eller HTTPS-adresse til ComfyUI uden login, parametre eller fragment.':
    'Enter an HTTP or HTTPS address for ComfyUI without credentials, parameters or fragments.',
  'Kontrollér model-id i Open WebUI.': 'Check the model ID in Open WebUI.',
  'Vælg en workflowfil til den nye ComfyUI-adresse.': 'Choose a workflow for the new ComfyUI address.',
  'ComfyUI svarede ikke i tide.': 'ComfyUI did not respond in time.',
  'Kunne ikke læse svaret fra ComfyUI. Kontrollér serveradressen og workflowet.':
    'Could not read the ComfyUI response. Check the URL and workflow.',
  'Angiv en billedprompt på højst 20.000 tegn.': 'Enter an image prompt of up to 20,000 characters.',
  'Tilslut ComfyUI under Indstillinger.': 'Connect ComfyUI in Settings.',
  'ComfyUI afviste workflowet. Kontrollér noder og modeller i ComfyUI.':
    'ComfyUI rejected the workflow. Check the nodes and models in ComfyUI.',
  'ComfyUI returnerede ikke et job-id.': 'ComfyUI did not return a job ID.',
  'Billedjobbet er udløbet. Generér igen.': 'The image job expired. Generate again.',
  'Ugyldigt svar fra ComfyUI.': 'Invalid response from ComfyUI.',
  'ComfyUI kunne ikke færdiggøre billedet. Se loggen i ComfyUI.': 'ComfyUI could not finish the image. Check the ComfyUI log.',
  'Ingen billeder fra den valgte node. Kontrollér billednodens id.':
    'No images from the selected node. Check the output node ID.',
  'Ugyldig billedsti fra ComfyUI.': 'Invalid image path from ComfyUI.',
  'ComfyUI returnerede ikke et understøttet billede.': 'ComfyUI did not return a supported image.',
  'Gallerimappen må ikke være et link.': 'The gallery directory cannot be a symbolic link.',
  'Vælg en PNG på højst 24 MB til galleriet.': 'Choose a PNG up to 24 MB for the gallery.',
  'Ugyldigt galleribillede. Brug PNG på højst 24 megapixel og 8192 pixel pr. side.':
    'Invalid gallery image. Use a PNG up to 24 megapixels and 8192 pixels per side.',
  'Kunne ikke hente modeller. Kontrollér forbindelsen til Open WebUI.':
    'Could not load models. Check the Open WebUI connection.',
  'Vælg en startmodel, der hører til figuren.': 'Choose a starting model assigned to this character.',
  'Kontrollér interval, ventetid, sandsynlighed og model for automatikken.':
    'Check the automation interval, wait, chance and planning model.',
  'Kontrollér model, tekst, antal, længde og sprog.': 'Check the model, text, count, length and language.',
  'Open WebUI afviste skrivekaldet. Kontrollér model og adgang.':
    'Open WebUI rejected the writing request. Check the model and permissions.',
  'Modellen gav ingen færdig tekst. Prøv igen eller vælg en anden model.':
    'The model did not return a complete text. Try again or choose another model.',
  'Vælg en gyldig plads i garderoben.': 'Choose a valid wardrobe slot.',
  'Modellen ramte ikke den ønskede tøjtype efter to forsøg. Prøv igen eller vælg en anden model.':
    'The model missed the requested garment type twice. Try again or choose another model.',
  'Modellen foreslog tøj til andre pladser to gange. Prøv at angive en bestemt tøjtype.':
    'The model suggested clothing for other slots twice. Try specifying an item type.',
  'Modellen gav ikke det ønskede antal forskellige beklædningsdele med navn og prompttekst. Prøv igen.':
    'The model did not return the requested number of distinct garments with names and prompt text. Try again.',
  'Modellen gav ikke det ønskede antal forskellige aktiviteter. Prøv igen.':
    'The model did not return the requested number of distinct activities. Try again.',
  'Open WebUI svarede ikke i tide. Prøv igen.': 'Open WebUI timed out. Try again.',
  'Kunne ikke læse svaret fra Open WebUI. Prøv igen.': 'Could not read the Open WebUI response. Try again.',
  'Indtast adressen og nøglen til Open WebUI igen.': 'Re-enter the Open WebUI URL and API key.',
  'Angiv en HTTP- eller HTTPS-adresse til Open WebUI uden login, parametre eller fragment.':
    'Enter an HTTP or HTTPS URL for Open WebUI without credentials, query or fragment.',
  'Ugyldigt filter-id.': 'Invalid filter ID.',
  'Angiv API-nøglen til denne Open WebUI-adresse.': 'Enter the API key for this Open WebUI address.',
  'Angiv en gyldig Open WebUI-nøgle uden Bearer.': 'Enter a valid Open WebUI key without Bearer.',
  'Modellen kan ikke starte dette scenarie nu. Kontrollér deltager, tidspunkt, ugedag og mærkedag.':
    'The model cannot start this scenario now. Check the participant, time, weekday and special day.',
  'Tilslut Open WebUI under Indstillinger.': 'Connect Open WebUI in Settings.',
  "Tøjkategorier skal have entydige navne og gyldige id'er.":
    'Clothing categories need unique names and valid IDs.',
  'Vælg enten en fast eller tilfældig del pr. gyldig plads.':
    'Choose one fixed or random item per valid slot.',
  'Vælg mindst én kategori eller Alle kategorier.': 'Choose at least one category or Any category.',
  'Vælg forskellige tøjkategorier. Alle kategorier skal stå alene.':
    'Select distinct categories. Any category must be used on its own.',
  'Tøj uden kategori kan kun tilvælges for tilfældige dele med valgte kategorier.':
    'Only random garments filtered by category can include unassigned items.',
  'Tøj uden kategori kan kun tilvælges én gang pr. tilfældig plads med valgte kategorier.':
    'Include unassigned items only once per random slot filtered by category.',
  'Vælg enten bestemte tøjsæt, tilfældige tøjsæt eller tilfældige dele.':
    'Choose specific outfits, random outfits or random garments.',
  'Ukendt model.': 'Unknown model.',
  'Ukendt vejr.': 'Unknown weather.',
  'Ukendt scenarie.': 'Unknown scenario.',
  'Ukendt tøjplads.': 'Unknown clothing slot.',
  'Vælg en frisure, der hører til figuren.': 'Choose one of this character’s hairstyles.',
  'Kontrollér frisurens id, navn og beskrivelse.': 'Check the hairstyle ID, name and description.',
  'Kontrollér figur og frisure i scenariet.': 'Check the character and hairstyle in the scenario.',
  'Vælg tøj, der passer til pladsen.': 'Choose a garment that fits this slot.',
  'Vælg én eksisterende beklædningsdel eller ét tøjsæt fra figurens garderobe pr. ekstra lag.':
    'Choose one existing garment or outfit from the character’s wardrobe for each extra layer.',
  'Ugyldigt chat-id.': 'Invalid chat ID.',
  'Ugyldigt scenevalg eller besked-id.': 'Invalid scene mode or message ID.',
  'Angiv model.': 'Enter a model ID.',
  'Angiv localTime som HH:mm.': 'Use HH:mm for localTime.',
  'Vælg en gyldig dato og et klokkeslæt til prøven.': 'Choose a valid date and time for the preview.',
  'Figuren deltager ikke i denne chats scenarie.': 'This character is not part of this scenario.',
  'Figuren kan ikke starte det valgte scenarie på dette tidspunkt.':
    'This character cannot start the selected scenario at this time.',
  'Vælg enten døgnrytme eller et scenarie.': 'Choose either the daily routine or a scenario.',
  'Vælg mindst én gyldig ugedag og kun én af hver.': 'Select at least one valid weekday and only one of each.',
  'Scenariet er slået fra eller gælder ikke denne dato.': 'This scenario is off or unavailable on this day.',
  'Kataloget er ændret på disken. Kopiér dine ændringer, og genindlæs siden.':
    'The catalog has changed on disk. Copy your edits and reload the page.',
  'Filen kunne ikke læses eller skrives. Kontrollér filadgangen.':
    'Cannot read or write the file. Check file permissions.',
  'Ugyldig scenariekopi.': 'Invalid scenario copy.',
  'Scenariet er allerede afsluttet.': 'This scenario has already ended.',
  'Scenariet findes ikke længere i arkivet.': 'This scenario is no longer in the archive.',
  'Chatten har allerede et aktivt scenarie. Afslut det først.':
    'This chat already has an active scenario. End it first.',
  'Scenariet er ændret i en anden fane. Opdatér listen og prøv igen.':
    'This scenario has changed. Refresh the list and try again.',
  'Angiv titel og scenarietekst.': 'Enter a title and scenario text.',
  'Vælg en PNG på højst 4 MB.': 'Choose a PNG file up to 4 MB.',
  'Ugyldig PNG eller for stort billede.': 'Invalid PNG or image too large.',
  'En figur mangler id eller indhold.': 'A character is missing its ID or content.',
  'Angiv katalog og prøvevalg.': 'Provide a catalog and preview settings.',
};

const validation = [
  [/^Vælg en periodechance mellem 0 og 100 i .*/, 'Choose a period chance between 0 and 100.'],
  [/^Vælg mellem 1 og 100 lodder pr. aktivitet i .*/, 'Choose between 1 and 100 tickets per activity.'],
  [
    /^Tøjkategorien '(.*)' findes ikke eller er stadig i brug\.$/,
    'Clothing category “$1” is missing or still in use.',
  ],
  [
    /^Ugyldigt fil-id i \w+ for '(.*)'\.$/,
    'Invalid file ID “$1”. Use letters, numbers, hyphens or underscores.',
  ],
  [/^Gentaget fil i \w+ for '(.*)'\.$/, 'Duplicate filename for “$1”. IDs must differ by more than case.'],
  [/^Filen '(.*)' findes allerede\.$/, 'The file “$1” already exists.'],
  [/^Ugyldigt klokkeslæt '(.*)'.*/, 'Invalid time “$1”. Use HH:mm.'],
  [/^Figuren '(.*)' mangler en systemprompt\.$/, 'Enter a system prompt for “$1”.'],
  [/^Ugyldig billedreference for '(.*)'\.$/, 'Invalid image reference for “$1”.'],
  [
    /^Kontrollér navn, beskrivelse og plads for '(.*)' hos '(.*)'\.$/,
    'Check the name, description and slot of “$1” for “$2”.',
  ],
  [/^Tøjsættet '(.*)' hos '(.*)' skal have .*/, 'Give outfit “$1” for “$2” a name and at least one garment.'],
  [
    /^'(.*)' passer ikke på pladsen '(.*)' i sættet '(.*)' hos '(.*)'\.$/,
    '“$1” does not fit slot “$2” in outfit “$3” for “$4”.',
  ],
  [
    /^En periode hos '(.*)' mangler starttid eller navn\.$/,
    'A period for “$1” is missing a start time or name.',
  ],
  [/^'(.*)' hos '(.*)' har samme start- og sluttid\.$/, '“$1” for “$2” has identical start and end times.'],
  [/^Kontrollér navn, tekst og dato for mærkedagen .*/, 'Check the name, text and date of the special day.'],
  [/^Vælg en aktivitet, beklædning, frisure, vejrregel eller mærkedag i .*/, 'Choose an activity, clothing, a hairstyle, a weather rule or a special day for this period.'],
  [/^Kontrollér vejrreglerne i .*/, 'Check the weather codes and descriptions for this period.'],
  [
    /^Ukendt eller gentaget tøjsæt i .*/,
    'Unknown or duplicate outfit. Check references in periods, defaults and scenarios.',
  ],
  [/^Kontrollér tekst og vejr for scenariet '(.*)'\.$/, 'Check the text and weather for “$1”.'],
  [/^Angiv en chance mellem 0 og 100 for scenariet '(.*)'\.$/, 'Enter a chance from 0 to 100 for “$1”.'],
  [/^Kontrollér deltageren '(.*)' i '(.*)'\..*/, 'Check “$1” in “$2”. Enter both times or leave both blank.'],
  [
    /^Kontrollér figur og scenarie for modellen '(.*)'\.$/,
    'Check the character and scenario for model “$1”.',
  ],
];
export function serverMessage(message) {
  if (!message || locale === 'da-DK') return message;
  if (Object.hasOwn(errors, message)) return errors[message];
  for (const [pattern, replacement] of validation) {
    if (pattern.test(message)) return message.replace(pattern, replacement);
  }
  return message;
}
