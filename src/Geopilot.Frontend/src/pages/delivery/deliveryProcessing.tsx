import { SyntheticEvent, useContext, useEffect, useMemo, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import BlockIcon from "@mui/icons-material/Block";
import ExpandMoreIcon from "@mui/icons-material/ExpandMore";
import FileDownloadIcon from "@mui/icons-material/FileDownload";
import { Accordion, AccordionDetails, AccordionSummary, Alert, Stack, Typography } from "@mui/material";
import { StepResultResponse, StepState } from "../../api/generated";
import { px2rem } from "../../appTheme.ts";
import { Button } from "../../components/buttons.tsx";
import { ScrollMarginContext } from "../../components/scrollMargin/ScrollMarginContext.tsx";
import { StepIcon } from "../../components/stepIcon.tsx";
import { scrollIntoFullView } from "../../components/visualizations/scrollIntoFullView.ts";
import { VisualizationLoader } from "../../components/visualizations/visualizationLoader.tsx";
import { useLocalized } from "../../hooks/useLocalized.ts";
import { DeliveryContent } from "./deliveryContent.tsx";
import { DeliveryContext } from "./deliveryContext.tsx";
import { isProcessingDeliverable } from "./deliveryUtils.tsx";

const stepHasContent = (step: StepResultResponse) =>
  Boolean(step.failureNotice) ||
  Boolean(step.conditionMessage) ||
  Boolean(step.statusMessage) ||
  step.downloads.length > 0 ||
  (step.visualizations?.length ?? 0) > 0;

// A skipped step shows its reason in its row and has nothing more to expand.
const stepIsExpandable = (step: StepResultResponse) =>
  step && step.state !== StepState.Pending && step.state !== StepState.Skipped && stepHasContent(step);

const TERMINAL_STATES: ReadonlySet<StepState> = new Set<StepState>([
  StepState.Success,
  StepState.Error,
  StepState.Cancelled,
  StepState.Skipped,
  StepState.Warning,
  StepState.DeliveryRestriction,
]);

export const DeliveryProcessing = () => {
  const { t } = useTranslation();
  const { localized } = useLocalized();

  const {
    isProcessing,
    processingResponse,
    activeStep,
    lastCompletedStep,
    steps: deliverySteps,
    continueToNextStep,
  } = useContext(DeliveryContext);
  const { scrollMarginTop, scrollMarginBottom } = useContext(ScrollMarginContext);
  const [expandedStepIds, setExpandedStepIds] = useState<Set<string>>(new Set());
  const autoExpandedIds = useRef<Set<string>>(new Set());

  const steps = useMemo(() => processingResponse?.steps ?? [], [processingResponse?.steps]);
  const stepRefs = useRef<Record<string, HTMLDivElement | null>>({});
  const [scrollToStep, setScrollToStep] = useState<StepResultResponse | null>(null);

  // Auto-expand each step once it has reached a terminal state and can be expanded.
  // State and content can arrive in separate polls, so we re-evaluate on
  // every update and only auto-expand each step once — manual collapses afterward
  // are respected because we track which ids we've already auto-expanded.
  useEffect(() => {
    if (steps.length === 0) return;

    const newlyExpanded: string[] = [];
    for (const step of steps) {
      if (autoExpandedIds.current.has(step.id)) continue;
      if (!TERMINAL_STATES.has(step.state)) continue;
      if (!stepIsExpandable(step)) continue;

      autoExpandedIds.current.add(step.id);
      newlyExpanded.push(step.id);
    }

    if (newlyExpanded.length === 0) return;
    setExpandedStepIds(prev => {
      const next = new Set(prev);
      for (const id of newlyExpanded) next.add(id);
      return next;
    });
    setScrollToStep(steps.find(s => s.id === newlyExpanded[newlyExpanded.length - 1]) ?? null);
  }, [steps]);

  // Scroll after the accordion is expanded
  const handleStepExpanded = (stepId: string) => () => {
    if (scrollToStep?.id !== stepId) return;
    const element = stepRefs.current[stepId];
    if (element) scrollIntoFullView(element);
    setScrollToStep(null);
  };

  const download = (url: string, fileName: string) => {
    const anchor = document.createElement("a");
    anchor.href = url;
    anchor.download = fileName;
    anchor.click();
  };

  const handleAccordionChange = (stepId: string) => (_event: SyntheticEvent, isExpanded: boolean) => {
    setExpandedStepIds(prev => {
      const next = new Set(prev);
      if (isExpanded) {
        next.add(stepId);
      } else {
        next.delete(stepId);
      }
      return next;
    });
  };

  // Only offered while this step is the furthest the user has been, so it disappears once the delivery step
  // has been opened.
  const showContinue = activeStep > lastCompletedStep && activeStep < deliverySteps.size - 1;

  const buttons = showContinue ? (
    <Button
      variant="contained"
      label="continue"
      disabled={isProcessing || !isProcessingDeliverable(processingResponse)}
      onClick={continueToNextStep}
    />
  ) : undefined;

  return (
    <DeliveryContent title="processing" buttons={buttons} hideBox={true}>
      {steps.map((step, index) => {
        const isExpandable = stepIsExpandable(step);
        const isExpanded = isExpandable && expandedStepIds.has(step.id);
        const isSkipped = step.state === StepState.Skipped;
        const isMuted = isSkipped || step.state === StepState.Pending;

        return (
          <Accordion
            key={step.id}
            ref={el => {
              stepRefs.current[step.id] = el;
            }}
            expanded={isExpanded}
            onChange={isExpandable ? handleAccordionChange(step.id) : undefined}
            slotProps={{ transition: { onEntered: handleStepExpanded(step.id) } }}
            sx={{ position: "relative", scrollMarginTop, scrollMarginBottom }}
            data-cy={`processing-step-${step.id}`}>
            <AccordionSummary expandIcon={isExpandable ? <ExpandMoreIcon /> : null}>
              <Stack direction="row" sx={{ flexGrow: 1, alignItems: "flex-start", flexWrap: "nowrap" }}>
                <StepIcon step={index + 1} state={step.state} variant={"outlined"} />
                <Stack
                  direction={{ xs: "column", sm: "row" }}
                  spacing={{ xs: 0, sm: 4 }}
                  sx={{ flexGrow: 1, minWidth: 0, alignItems: { sm: "baseline" } }}>
                  <Typography
                    variant="h4"
                    data-cy="step-name"
                    sx={{
                      margin: 0,
                      flexShrink: { sm: 0 },
                      // As high as the step icon, so the icon stays level with the first line when the reason wraps.
                      lineHeight: px2rem(28),
                      color: isMuted ? "text.secondary" : undefined,
                    }}>
                    {localized(step.name)}
                  </Typography>
                  {isSkipped && step.conditionMessage && (
                    <Typography
                      variant="body1"
                      data-cy="skip-reason"
                      sx={{ color: "text.secondary", marginLeft: { sm: "auto" } }}>
                      {localized(step.conditionMessage)}
                    </Typography>
                  )}
                </Stack>
              </Stack>
            </AccordionSummary>
            <AccordionDetails>
              <Stack>
                {step.failureNotice && <Alert severity="error">{localized(step.failureNotice)}</Alert>}
                {step.conditionMessage &&
                  !isSkipped &&
                  (step.state === StepState.DeliveryRestriction ? (
                    <Alert severity="error" icon={<BlockIcon fontSize="inherit" />}>
                      {t("deliveryNotPossible")}: {localized(step.conditionMessage)}
                    </Alert>
                  ) : (
                    <Alert severity={step.state === StepState.Warning ? "warning" : "error"}>
                      {localized(step.conditionMessage)}
                    </Alert>
                  ))}
                {step.statusMessage && <Typography variant="body1">{localized(step.statusMessage)}</Typography>}
                {step.downloads.length > 0 && (
                  <Stack direction="row" sx={{ alignItems: "center", flexWrap: "wrap" }}>
                    {step.downloads.map(d => (
                      <Button
                        key={d.originalFileName}
                        onClick={() => download(d.url, d.originalFileName)}
                        startIcon={<FileDownloadIcon />}
                        data-cy={`${d.originalFileName}-button`}>
                        {d.originalFileName}
                      </Button>
                    ))}
                  </Stack>
                )}
                {isExpanded && step.visualizations?.map(v => <VisualizationLoader key={v.url} url={v.url} />)}
              </Stack>
            </AccordionDetails>
          </Accordion>
        );
      })}
    </DeliveryContent>
  );
};
