import { createElement } from "react";
import CheckIcon from "@mui/icons-material/Check";
import ExpandMoreIcon from "@mui/icons-material/ExpandMore";
import { alpha, createTheme, Shadows, ThemeOptions } from "@mui/material/styles";
import { Spacing } from "@mui/system";
import { themePalette } from "./appPalette";

const defaultTheme = createTheme();

const themeShadows: Shadows = [...defaultTheme.shadows];
export const themeSpacing: Spacing = createTheme({ spacing: (factor: number) => 8 * factor }).spacing;

export const NEOGEO_LETTERSPACING = "0.05em";
export const NEOGEO_FONTWEIGHT_REGULAR = 400;
export const NEOGEO_FONTWEIGHT_BOLD = 600;
export const px2rem = (pxValue: number) => `${pxValue / 16}rem`;
/** Width and height of the square a state icon stands in, so icons and titles line up. */
export const STATE_ICON_FRAME_SIZE = px2rem(28);

const DEFAULT_BORDER_RADIUS = 4;
const themeRadius: ThemeOptions["radius"] = {
  none: "0px",
  default: `${DEFAULT_BORDER_RADIUS}px`,
  full: "50%",
};

// The gap in the border of an outlined field is sized by a hidden copy of the label in a smaller font. Without its own
// letter spacing in em, it keeps the spacing of the input in px (or the pickers' own) and misses the shrunk label.
const notchLegendSpacing = { "& legend": { letterSpacing: NEOGEO_LETTERSPACING } };

interface OutlinedButtonColors {
  border: string;
  main: string;
  dark: string;
  hover: string;
}

// Keyboard focus draws its second pixel of border as an inset shadow, so the content does not shift.
const outlinedButtonStyle = ({ border, main, dark, hover }: OutlinedButtonColors) => ({
  color: main,
  backgroundColor: themePalette.background.content,
  border: `1px solid ${border}`,
  borderRadius: themeRadius.default,
  "&:hover": {
    color: dark,
    backgroundColor: hover,
    borderColor: main,
  },
  "&.Mui-focusVisible": {
    borderColor: main,
    boxShadow: `inset 0 0 0 1px ${main}`,
  },
  "&.Mui-selected, &.Mui-selected:hover, &.active": {
    backgroundColor: themePalette.primary.states.selected,
  },
  "&.Mui-disabled": {
    color: themePalette.primary.states.disabledBackground,
    borderColor: themePalette.primary.states.disabledBackground,
  },
});

const outlinedPrimaryButton = outlinedButtonStyle({
  border: themePalette.primary.light,
  main: themePalette.primary.main,
  dark: themePalette.primary.dark,
  hover: themePalette.primary.states.hover,
});

export const geopilotTheme = createTheme({
  palette: themePalette,
  shadows: themeShadows,
  spacing: themeSpacing,
  shape: { borderRadius: DEFAULT_BORDER_RADIUS },
  radius: themeRadius,
  breakpoints: {
    values: {
      xs: 0,
      sm: 600,
      md: 1004,
      lg: 1200,
      xl: 1536,
    },
  },
  typography: {
    fontFamily: "NeoGeo, sans-serif",
    allVariants: {
      letterSpacing: NEOGEO_LETTERSPACING,
    },
    body1: {
      fontSize: px2rem(16),
      lineHeight: 1.5,
    },
    body2: {
      fontSize: px2rem(14),
      lineHeight: 1.43,
    },
    caption: {
      fontSize: px2rem(12),
      lineHeight: 1.66,
      letterSpacing: "0.1em",
    },
    subtitle1: {
      fontSize: px2rem(16),
      lineHeight: 1.75,
    },
    subtitle2: {
      fontSize: px2rem(14),
      lineHeight: 1.57,
    },
    h1: {
      fontSize: px2rem(28),
      fontWeight: NEOGEO_FONTWEIGHT_BOLD,
      lineHeight: 1.17,
      marginTop: px2rem(16),
      marginBottom: px2rem(8),
    },
    h2: {
      fontSize: px2rem(24),
      fontWeight: NEOGEO_FONTWEIGHT_BOLD,
      lineHeight: 1.2,
      marginTop: px2rem(16),
      marginBottom: px2rem(8),
    },
    h3: {
      fontSize: px2rem(20),
      fontWeight: NEOGEO_FONTWEIGHT_BOLD,
      lineHeight: 1.17,
      marginTop: px2rem(16),
      marginBottom: px2rem(8),
    },
    h4: {
      fontSize: px2rem(18),
      fontWeight: NEOGEO_FONTWEIGHT_BOLD,
      lineHeight: 1.235,
      marginTop: px2rem(16),
      marginBottom: px2rem(8),
    },
    h5: {
      fontSize: px2rem(16),
      fontWeight: NEOGEO_FONTWEIGHT_BOLD,
      lineHeight: 1.334,
      marginTop: px2rem(16),
      marginBottom: px2rem(8),
    },
    h6: {
      fontSize: px2rem(14),
      fontWeight: NEOGEO_FONTWEIGHT_BOLD,
      lineHeight: 1.16,
      marginTop: px2rem(16),
      marginBottom: px2rem(8),
    },
  },
  components: {
    MuiTypography: {
      defaultProps: {
        color: "textPrimary",
      },
      styleOverrides: {
        root: {
          "&.Mui-disabled": {
            opacity: "60%",
            cursor: "default",
            color: themePalette.text.disabled,
          },
        },
      },
    },
    MuiAvatar: {
      styleOverrides: {
        root: {
          backgroundColor: themePalette.primary.main,
          color: themePalette.primary.contrast,
          fontSize: px2rem(20),
          lineHeight: px2rem(20),
        },
      },
    },
    MuiTextField: {
      defaultProps: {
        size: "small",
      },
      styleOverrides: {
        root: {
          borderRadius: themeRadius.default,
          flex: "1",

          "& .MuiSelect-select": {
            alignContent: "center",
          },

          "&.readonly": {
            pointerEvents: "none",
          },
        },
      },
    },
    MuiSelect: {
      defaultProps: {
        IconComponent: ExpandMoreIcon,
      },
      styleOverrides: {
        icon: {
          color: themePalette.primary.main,
        },
      },
    },
    MuiInputLabel: {
      defaultProps: {
        shrink: true,
      },
      styleOverrides: {
        root: {
          fontSize: px2rem(16),
          lineHeight: px2rem(16),
        },
      },
    },
    MuiOutlinedInput: {
      defaultProps: {
        notched: true,
      },
      styleOverrides: {
        notchedOutline: {
          borderColor: themePalette.primary.light,
          ...notchLegendSpacing,
        },
        input: {
          fontSize: px2rem(16),
          lineHeight: px2rem(24),
        },
        root: {
          backgroundColor: themePalette.background.content,
          "&:hover .MuiOutlinedInput-notchedOutline": {
            borderColor: themePalette.primary.main,
          },
          "&.Mui-focused .MuiOutlinedInput-notchedOutline": {
            borderColor: themePalette.primary.main,
          },
          "&.Mui-error:hover .MuiOutlinedInput-notchedOutline": {
            borderColor: themePalette.error.dark,
          },
          "&.Mui-error.Mui-focused .MuiOutlinedInput-notchedOutline": {
            borderColor: themePalette.error.dark,
          },
        },
      },
    },
    MuiPickersTextField: {
      defaultProps: {
        size: "small",
      },
      styleOverrides: {
        root: {
          flex: "1",
        },
      },
    },
    MuiPickersOutlinedInput: {
      defaultProps: {
        notched: true,
      },
      styleOverrides: {
        notchedOutline: {
          borderColor: themePalette.primary.light,
          ...notchLegendSpacing,
        },
        root: {
          backgroundColor: themePalette.background.content,
          "&:hover .MuiPickersOutlinedInput-notchedOutline, &.Mui-focused .MuiPickersOutlinedInput-notchedOutline": {
            borderColor: themePalette.primary.main,
          },
        },
      },
    },
    MuiPickerPopper: {
      styleOverrides: {
        paper: {
          border: `1px solid ${themePalette.primary.light}`,
          borderRadius: themeRadius.default,
        },
      },
    },
    MuiPickersToolbar: {
      styleOverrides: {
        root: {
          // The heading margins of the app would push the picked date and time out of line.
          "& .MuiTypography-h3, & .MuiTypography-h4, & .MuiTypography-h5": {
            marginTop: 0,
            marginBottom: 0,
          },
        },
      },
    },
    MuiDateTimePickerToolbar: {
      styleOverrides: {
        // On the line of the date rather than between the year and the date.
        timeContainer: {
          alignSelf: "flex-end",
        },
      },
    },
    MuiPickersLayout: {
      styleOverrides: {
        actionBar: {
          padding: themeSpacing(1.5),
        },
      },
    },
    MuiButton: {
      defaultProps: {
        color: "primary",
        variant: "outlined",
        size: "large",
      },
      styleOverrides: {
        root: {
          textTransform: "none",
          fontWeight: "500",
          borderRadius: themeRadius.default,
          boxShadow: "none",
          "&:hover": {
            boxShadow: "none",
          },
          "&.MuiButton-contained": {
            color: themePalette.primary.contrast,
          },
          "&.Mui-disabled": {
            "&.MuiButton-text": {
              backgroundColor: "transparent",
              color: themePalette.primary.states.disabledBackground,
            },
            "&.MuiButton-contained": {
              backgroundColor: themePalette.primary.states.disabledBackground,
              color: themePalette.primary.contrast,
            },
          },
          "&.MuiButton-sizeSmall .MuiButton-icon > :nth-of-type(1)": { fontSize: px2rem(18) },
          "&.MuiButton-sizeMedium .MuiButton-icon > :nth-of-type(1)": { fontSize: px2rem(20) },
          "&.MuiButton-sizeLarge .MuiButton-icon > :nth-of-type(1)": { fontSize: px2rem(22) },
        },
        outlined: ({ ownerState }) =>
          ownerState.color === "error"
            ? outlinedButtonStyle({
                border: alpha(themePalette.error.main, 0.5),
                main: themePalette.error.main,
                dark: themePalette.error.dark,
                hover: themePalette.error.hover,
              })
            : outlinedPrimaryButton,
        sizeSmall: {
          fontSize: px2rem(14),
          lineHeight: px2rem(22),
        },
        sizeMedium: {
          fontSize: px2rem(16),
          lineHeight: px2rem(24),
        },
        sizeLarge: {
          fontSize: px2rem(16),
          lineHeight: px2rem(26),
        },
      },
    },
    MuiIconButton: {
      defaultProps: {
        color: "primary",
      },
      styleOverrides: {
        root: {
          boxShadow: "none",
        },
        colorPrimary: {
          color: themePalette.primary.main,
          "&:hover": {
            backgroundColor: "transparent",
            color: themePalette.primary.dark,
          },
          "&:disabled": {
            color: themePalette.primary.states.disabledBackground,
          },
        },
        colorPrimaryContained: {
          backgroundColor: themePalette.primary.main,
          color: themePalette.primary.contrast,
          borderRadius: themeRadius.default,
          "&:hover": {
            backgroundColor: themePalette.primary.dark,
          },
          "&:disabled": {
            backgroundColor: themePalette.primary.states.disabledBackground,
          },
        },
        colorPrimaryOutlined: {
          ...outlinedPrimaryButton,
          padding: `calc(${themeSpacing(1)} - 1px)`,
        },
      },
    },
    MuiButtonGroup: {
      styleOverrides: {
        root: {
          "&.MuiButtonGroup-vertical .MuiIconButton-root": {
            borderRadius: themeRadius.none,
            "&:not(:first-of-type)": {
              marginTop: "-1px",
            },
            "&:first-of-type": {
              borderTopLeftRadius: themeRadius.default,
              borderTopRightRadius: themeRadius.default,
            },
            "&:last-of-type": {
              borderBottomLeftRadius: themeRadius.default,
              borderBottomRightRadius: themeRadius.default,
            },
            "&:hover, &.Mui-focusVisible": {
              zIndex: 1,
            },
          },
        },
      },
    },
    MuiFormHelperText: {
      styleOverrides: {
        root: {
          fontStyle: "italic",
          fontSize: px2rem(12),
          lineHeight: 1.66,
        },
      },
    },
    MuiAppBar: {
      styleOverrides: {
        root: {
          boxShadow: "none",
        },
      },
    },
    MuiDataGrid: {
      styleOverrides: {
        root: {
          height: "auto",
          "& .MuiTablePagination-toolbar p": {
            margin: "auto",
          },
        },
      },
    },
    MuiTableCell: {
      styleOverrides: {
        head: {
          color: themePalette.text.secondary,
          fontWeight: NEOGEO_FONTWEIGHT_REGULAR,
        },
      },
    },
    MuiStepLabel: {
      styleOverrides: {
        label: {
          fontSize: px2rem(16),
          letterSpacing: NEOGEO_LETTERSPACING,
          "&.Mui-active": {
            fontWeight: NEOGEO_FONTWEIGHT_BOLD,
          },
          "&.Mui-completed": {
            fontWeight: NEOGEO_FONTWEIGHT_BOLD,
          },
        },
      },
    },
    MuiTab: {
      styleOverrides: {
        root: {
          textTransform: "none",
        },
      },
    },
    MuiStepContent: {
      styleOverrides: {
        root: {
          padding: `${themeSpacing(3)} 0 0 ${themeSpacing(5)}`,
        },
      },
    },
    MuiListItemButton: {
      styleOverrides: {
        root: {
          "&.Mui-selected": {
            backgroundColor: themePalette.primary.states.selected,
          },
          "&:hover": {
            backgroundColor: alpha(themePalette.primary.main, 0.04),
          },
        },
      },
    },
    MuiListItemText: {
      styleOverrides: {
        root: {
          overflow: "hidden",
        },
        primary: {
          overflowWrap: "break-word",
        },
        secondary: {
          overflowWrap: "break-word",
        },
      },
    },
    MuiDialog: {
      styleOverrides: {
        paper: {
          padding: themeSpacing(3),
          gap: themeSpacing(2),
        },
      },
    },
    MuiDialogTitle: {
      styleOverrides: {
        root: {
          fontSize: px2rem(24),
          fontWeight: NEOGEO_FONTWEIGHT_BOLD,
          letterSpacing: NEOGEO_LETTERSPACING,
          padding: "0",
          margin: "0",
        },
      },
    },
    MuiDialogContent: {
      styleOverrides: {
        root: {
          padding: "0",
        },
      },
    },
    MuiDialogActions: {
      styleOverrides: {
        root: {
          padding: "0",
          "& > :not(:first-of-type)": {
            marginLeft: themeSpacing(2),
          },
        },
      },
    },
    MuiTooltip: {
      styleOverrides: {
        tooltip: {
          backgroundColor: themePalette.tooltip.background,
          color: themePalette.primary.contrast,
          borderRadius: themeRadius.default,
          fontSize: px2rem(10),
          lineHeight: px2rem(14),
        },
        arrow: {
          color: themePalette.tooltip.background,
        },
      },
    },
    MuiChip: {
      styleOverrides: {
        root: {
          backgroundColor: alpha(themePalette.primary.main, 0.2),

          "& .MuiChip-deleteIcon": {
            color: alpha(themePalette.primary.main, 0.4),

            "&:hover": {
              color: alpha(themePalette.primary.main, 0.6),
            },
          },
        },
        label: {
          fontSize: px2rem(13),
          lineHeight: px2rem(18),
        },
      },
    },
    MuiBadge: {
      styleOverrides: {
        badge: {
          fontSize: px2rem(12),
          lineHeight: px2rem(20),
        },
      },
    },
    MuiMenuItem: {
      styleOverrides: {
        root: {
          fontSize: px2rem(16),
          lineHeight: 1.5,
        },
      },
    },
    MuiToggleButton: {
      defaultProps: {
        color: "primary",
      },
      styleOverrides: {
        root: {
          ...outlinedPrimaryButton,
          textTransform: "none",
          // Grouped buttons share one border, which a background painted under the border would cover.
          backgroundClip: "padding-box",
        },
        sizeSmall: {
          fontSize: px2rem(14),
          lineHeight: px2rem(22),
        },
        sizeMedium: {
          fontSize: px2rem(16),
          lineHeight: px2rem(24),
        },
        sizeLarge: {
          fontSize: px2rem(16),
          lineHeight: px2rem(26),
        },
      },
    },
    MuiToggleButtonGroup: {
      defaultProps: {
        color: "primary",
      },
    },
    MuiStack: { defaultProps: { spacing: 2, useFlexGap: true } },
    MuiAlert: {
      defaultProps: {
        iconMapping: {
          success: createElement(CheckIcon, { fontSize: "inherit" }),
        },
      },
      styleOverrides: {
        outlined: ({ theme, ownerState }) => {
          const paletteColor = theme.palette[ownerState.severity ?? ownerState.color ?? "success"];
          return {
            color: paletteColor.contrastText,
            backgroundColor: paletteColor.background,
            borderColor: paletteColor.main,
          };
        },
        message: {
          fontSize: px2rem(14),
          lineHeight: 1.43,
        },
      },
    },
    MuiAccordion: {
      defaultProps: {
        disableGutters: true,
      },
      styleOverrides: {
        root: {
          boxShadow: "none",
          border: `1px solid ${themePalette.primary.light}`,
          borderRadius: themeRadius.none,
          borderTop: 0, // collapsed items stack: rely on the item above's bottom border
          "&:before": {
            display: "none",
          },
          // First of a collapsed run (list top, or right after an expanded item)
          "&:first-of-type, .Mui-expanded + &": {
            borderTop: `1px solid ${themePalette.primary.light}`,
            borderTopLeftRadius: themeRadius.default,
            borderTopRightRadius: themeRadius.default,
          },
          // Last of a collapsed run (list bottom, or right before an expanded item)
          "&:last-of-type, &:has(+ .Mui-expanded)": {
            borderBottomLeftRadius: themeRadius.default,
            borderBottomRightRadius: themeRadius.default,
          },
          // Expanded: detach into its own rounded card with vertical spacing
          "&.Mui-expanded": {
            borderTop: `1px solid ${themePalette.primary.light}`,
            borderRadius: themeRadius.default,
            marginTop: themeSpacing(2),
            marginBottom: themeSpacing(2),
            "&:first-of-type": { marginTop: 0 },
            "&:last-of-type": { marginBottom: 0 },
          },
          // Only an accordion that expands has the icon, so only its header reacts to hover.
          "&:has(.MuiAccordionSummary-root:hover .MuiAccordionSummary-expandIconWrapper)": {
            borderColor: themePalette.primary.main,
          },
          // A collapsed item below a collapsed one shows the bottom border of that one as its top border.
          "&:not(.Mui-expanded):has(+ .MuiAccordion-root:not(.Mui-expanded) .MuiAccordionSummary-root:hover .MuiAccordionSummary-expandIconWrapper)":
            {
              borderBottomColor: themePalette.primary.main,
            },
        },
      },
    },
    MuiAccordionSummary: {
      styleOverrides: {
        root: {
          "&:not(:has(.MuiAccordionSummary-expandIconWrapper))": {
            cursor: "default",
          },
        },
        expandIconWrapper: {
          color: themePalette.primary.main,
        },
      },
    },
  },
});
