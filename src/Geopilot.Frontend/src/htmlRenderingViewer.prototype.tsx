// PROTOTYPE (HtmlRendering): the page of the standalone visualization file, with the same components as the wizard.
import { FC, useEffect, useMemo } from "react";
import { useTranslation } from "react-i18next";
import { GlobalStyles, Stack, ThemeProvider, ToggleButton, ToggleButtonGroup, Typography } from "@mui/material";
import { deDE, enUS, frFR, itIT } from "@mui/material/locale";
import { createTheme } from "@mui/material/styles";
import { isLanguage, Language } from "./appInterfaces";
import { geopilotTheme, NEOGEO_LETTERSPACING, px2rem } from "./appTheme";
import { renderVisualization, Visualization } from "./components/visualizations/visualizationRegistry";

const coreLocales: Record<Language, typeof enUS> = {
  [Language.DE]: deDE,
  [Language.EN]: enUS,
  [Language.FR]: frFR,
  [Language.IT]: itIT,
};

interface HtmlRenderingViewerProps {
  /** The envelope the file carries; undefined when it holds none that can be read. */
  visualization: Visualization | undefined;
}

export const HtmlRenderingViewer: FC<HtmlRenderingViewerProps> = ({ visualization }) => {
  const { t, i18n } = useTranslation();
  const language = isLanguage(i18n.resolvedLanguage) ? i18n.resolvedLanguage : Language.EN;
  const theme = useMemo(() => createTheme(geopilotTheme, coreLocales[language]), [language]);

  useEffect(() => {
    document.documentElement.lang = language;
  }, [language]);

  return (
    <ThemeProvider theme={theme}>
      <GlobalStyles
        styles={{
          ":root": { fontFamily: '"NeoGeo", sans-serif', fontSize: px2rem(16), letterSpacing: NEOGEO_LETTERSPACING },
        }}
      />
      <Stack sx={{ position: "relative", px: 2, pb: 2, gap: 2 }}>
        {/* MapListLayout puts its fullscreen button at the top right of the nearest positioned box, in the wizard the
            step. Here that is the page, so the header leaves that corner free and is as high as the button. */}
        <Stack direction="row" sx={{ alignItems: "center", gap: 3, minHeight: px2rem(56) }}>
          <Typography variant="h5">geopilot</Typography>
          <ToggleButtonGroup
            size="small"
            exclusive
            value={language}
            onChange={(_, selected: Language | null) => selected && i18n.changeLanguage(selected)}>
            {Object.values(Language).map(option => (
              <ToggleButton key={option} value={option}>
                {option.toUpperCase()}
              </ToggleButton>
            ))}
          </ToggleButtonGroup>
        </Stack>
        {visualization ? (
          renderVisualization(visualization)
        ) : (
          <Typography color="error">{t("visualizationLoadFailed")}</Typography>
        )}
      </Stack>
    </ThemeProvider>
  );
};
