import { useMediaQuery, useTheme } from "@mui/material";
import { ApiError, LocalizedText, NormalizedProcessingJobResponse } from "../../api/apiInterfaces";
import {
  ProcessingJobResponse,
  ProcessingState,
  RunOutcomeKind,
  StepResultResponse,
  StepState,
} from "../../api/generated";
import { TranslationKey } from "../../appInterfaces";
import { themeSpacing } from "../../appTheme.ts";

const APP_HEADER_HEIGHT = "60px";
export const STEPPER_HEIGHT = "62px";

/** Top position of the delivery stepper for different screen sizes. */
export const stepperTopPosition = {
  default: `calc(${APP_HEADER_HEIGHT} + ${themeSpacing(5)})`,
  xs: `calc(${APP_HEADER_HEIGHT} + ${themeSpacing(1)})`,
};

/** Top position of the delivery content for different screen sizes. */
export const contentTopPosition = {
  default: stepperTopPosition.default,
  sm: `calc(${stepperTopPosition.default} + ${STEPPER_HEIGHT} + ${themeSpacing(2)})`,
  xs: `calc(${stepperTopPosition.xs} + ${STEPPER_HEIGHT} + ${themeSpacing(1)})`,
};

/** Gets the current top position of the delivery content based on the screen size. */
export const useContentTopPosition = () => {
  const theme = useTheme();
  const isSm = useMediaQuery(theme.breakpoints.down("md"));
  const isXs = useMediaQuery(theme.breakpoints.down("sm"));
  return isXs ? contentTopPosition.xs : isSm ? contentTopPosition.sm : contentTopPosition.default;
};

export function isProcessingDeliverable(job?: NormalizedProcessingJobResponse) {
  return job?.state === StepState.Success || job?.state === StepState.Warning;
}

/** How often in a row the wizard reruns a processing that a shutdown of geopilot cancelled. */
export const maxReruns = 2;

/** Whether a shutdown of geopilot cancelled the job, not its data, so that its upload may start a new job. */
export function isCancelledByShutdown(job: NormalizedProcessingJobResponse) {
  return job.state === StepState.Cancelled && job.runOutcome === RunOutcomeKind.ShutDown;
}

// shortcut: fixed timings, make them settings if operations needs others
/**
 * How long after the first failed request the wizard stops waiting for geopilot: long enough for a new instance to
 * start, its migrations included, and for a short drain.
 */
export const unreachableGiveUpAfterMs = 15 * 60 * 1000;

/** How long the wizard waits before it asks an unreachable geopilot again: two seconds, then twice as long each time, at most thirty. */
export function nextUnreachableDelay(previousDelay?: number) {
  return previousDelay === undefined ? 2000 : Math.min(previousDelay * 2, 30_000);
}

/** What a proxy in front of geopilot answers while geopilot itself cannot be reached. */
const unreachableStatuses = [502, 503, 504];

/**
 * Whether a failed request means that geopilot cannot be reached for now, as while it restarts, so that asking again
 * may succeed. A network error has no status.
 */
export function isUnreachableError(error: unknown) {
  return error instanceof ApiError && (error.status === undefined || unreachableStatuses.includes(error.status));
}

/**
 * Normalizes a raw processing job into the model used across the app: the job-level {@link ProcessingState}
 * is mapped onto the shared {@link StepState}. Only `"failed"` needs translating (to {@link StepState.Error});
 * every other job state shares its string value with a {@link StepState} member.
 */
export function normalizeProcessingJob(job: ProcessingJobResponse): NormalizedProcessingJobResponse {
  return { ...job, state: processingStateToStepState(job.state) };
}

const processingStateToStepState = (state: ProcessingState): StepState => {
  if (state === ProcessingState.Failed) {
    return StepState.Error;
  }
  return state;
};

export function getConditionMessages(steps: StepResultResponse[], state: StepState): LocalizedText[] {
  return steps
    .filter(step => step.state === state)
    .map(step => step.conditionMessage)
    .filter((message): message is LocalizedText => message != null);
}

/**
 * What the processing node shows for a job that failed or was cancelled: the messages of its failed conditions and its
 * failure notice, or only its state when it has neither.
 */
export function getFailureMessages(job: NormalizedProcessingJobResponse): (TranslationKey | LocalizedText)[] {
  const messages = [...getConditionMessages(job.steps, StepState.Error), job.failureNotice].filter(
    (message): message is LocalizedText => message != null,
  );
  return messages.length > 0
    ? messages
    : [job.state === StepState.Cancelled ? "stepStateCancelled" : "stepStateFailed"];
}
