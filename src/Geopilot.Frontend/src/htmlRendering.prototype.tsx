// PROTOTYPE (HtmlRendering): entry of the standalone visualization file. A visualization process writes its envelope
// into the template (htmlRendering.prototype.html), and the viewer renders it with the components of the wizard.
import "./index.css";
import "./assets/fonts/fonts.css";
import ReactDOM from "react-dom/client";
import { I18nextProvider, initReactI18next } from "react-i18next";
import i18next from "i18next";
import LanguageDetector from "i18next-browser-languagedetector";
import de from "../public/locale/de/common.json";
import en from "../public/locale/en/common.json";
import fr from "../public/locale/fr/common.json";
import it from "../public/locale/it/common.json";
import { Language } from "./appInterfaces";
import { Visualization } from "./components/visualizations/visualizationRegistry";
import { HtmlRenderingViewer } from "./htmlRenderingViewer.prototype";

// The texts travel inside the file, as a file opened from disk cannot load /locale like the app does.
const i18n = i18next.createInstance();
i18n
  .use(LanguageDetector)
  .use(initReactI18next)
  .init({
    resources: { de: { common: de }, en: { common: en }, fr: { common: fr }, it: { common: it } },
    detection: {
      order: ["querystring", "navigator"],
      lookupQuerystring: "lng",
      caches: [],
      convertDetectedLanguage: detected => detected.split("-")[0],
    },
    react: { useSuspense: false, transSupportBasicHtmlNodes: true },
    load: "languageOnly",
    initAsync: false,
    fallbackLng: Language.EN,
    supportedLngs: Object.values(Language),
    ns: ["common"],
    defaultNS: "common",
    interpolation: { escapeValue: false, formatSeparator: "," },
  });

const readVisualization = (): Visualization | undefined => {
  const json = document.getElementById("geopilot-visualization")?.textContent;
  if (!json) return undefined;
  try {
    return JSON.parse(json);
  } catch {
    return undefined;
  }
};

ReactDOM.createRoot(document.getElementById("root")!).render(
  <I18nextProvider i18n={i18n}>
    <HtmlRenderingViewer visualization={readVisualization()} />
  </I18nextProvider>,
);
