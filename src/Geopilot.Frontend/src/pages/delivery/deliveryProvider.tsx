import { FC, PropsWithChildren, useCallback, useEffect, useMemo, useRef, useState } from "react";
import {
  ApiError,
  DeliveryStepState,
  LocalizedText,
  NormalizedProcessingJobResponse,
} from "../../api/apiInterfaces.ts";
import {
  DeliveryRequest,
  MandateSummary,
  ProcessingJobResponse,
  StartJobRequest,
  StepState,
  UploadSettingsResponse,
} from "../../api/generated";
import { TranslationKey } from "../../appInterfaces";
import { useGeopilotAuth } from "../../auth";
import useFetch from "../../hooks/useFetch.ts";
import { useLocalized } from "../../hooks/useLocalized.ts";
import useUpload from "../../hooks/useUpload.ts";
import { DeliveryContext } from "./deliveryContext";
import { DeliveryFileUpload } from "./deliveryFileUpload.tsx";
import {
  DeliveryStep,
  DeliveryStepEnum,
  DeliveryStepError,
  DeliverySubmitData,
  FileUploadStatus,
} from "./deliveryInterfaces.tsx";
import { DeliveryProcessing } from "./deliveryProcessing.tsx";
import { DeliverySelectMandate } from "./deliverySelectMandate.tsx";
import { DeliverySubmit } from "./deliverySubmit.tsx";
import {
  getConditionMessages,
  isCancelledByShutdown,
  isProcessingDeliverable,
  isUnreachableError,
  maxReruns,
  nextUnreachableDelay,
  normalizeProcessingJob,
  unreachableGiveUpAfterMs,
} from "./deliveryUtils.tsx";

// Gets the current steps while reusing previous steps if possible to keep their state (e.g. errors)
const getSteps = (previousSteps: Map<DeliveryStepEnum, DeliveryStep>, showDelivery: boolean) => {
  const newSteps: Map<DeliveryStepEnum, DeliveryStep> = new Map();
  newSteps.set(
    DeliveryStepEnum.Files,
    previousSteps.get(DeliveryStepEnum.Files) ?? {
      label: "files",
      content: completed => <DeliveryFileUpload completed={completed} />,
    },
  );

  newSteps.set(
    DeliveryStepEnum.Mandate,
    previousSteps.get(DeliveryStepEnum.Mandate) ?? {
      label: "mandate",
      content: completed => <DeliverySelectMandate completed={completed} />,
    },
  );

  newSteps.set(
    DeliveryStepEnum.Processing,
    previousSteps.get(DeliveryStepEnum.Processing) ?? {
      label: "processing",
      content: () => <DeliveryProcessing />,
    },
  );

  if (showDelivery) {
    newSteps.set(
      DeliveryStepEnum.Delivery,
      previousSteps.get(DeliveryStepEnum.Delivery) ?? {
        label: "delivery",
        content: completed => <DeliverySubmit completed={completed} />,
      },
    );
  }

  return newSteps;
};

/** The processing the wizard follows, with what it takes to rerun it after a shutdown of geopilot. */
interface ProcessingRun {
  jobId: string;
  uploadId: string;
  mandateId: number;
  reruns: number;
}

/** Since when the wizard finds geopilot unreachable, and how long it waited before the latest retry. */
interface Outage {
  since: number;
  delay: number;
}

export const DeliveryProvider: FC<PropsWithChildren> = ({ children }) => {
  const [lastCompletedStep, setLastCompletedStep] = useState(-1);
  const [activeStep, setActiveStep] = useState(0);
  const [isLoading, setIsLoading] = useState(false);
  const [isProcessing, setIsProcessing] = useState(false);
  const [processingStarted, setProcessingStarted] = useState(false);
  const [selectedFiles, setSelectedFiles] = useState<File[]>([]);
  const [fileUploadStatus, setFileUploadStatus] = useState<Map<string, FileUploadStatus>>(new Map());
  const [selectedMandate, setSelectedMandate] = useState<MandateSummary>();
  const [uploadId, setUploadId] = useState<string>();
  const [jobId, setJobId] = useState<string>();
  const [processingResponse, setProcessingResponse] = useState<NormalizedProcessingJobResponse>();
  const [uploadSettings, setUploadSettings] = useState<UploadSettingsResponse>();
  const [abortControllers, setAbortControllers] = useState<AbortController[]>([]);
  const { fetchApi } = useFetch();
  const { uploadFiles } = useUpload();
  const { user } = useGeopilotAuth();
  const { localized } = useLocalized();
  const prevUserRef = useRef(user);
  const [steps, setSteps] = useState<Map<DeliveryStepEnum, DeliveryStep>>(getSteps(new Map(), false));
  const [submittedData, setSubmittedData] = useState<DeliverySubmitData>();

  // Undefined while the sign-in is still resolving, null for an anonymous visitor.
  const userId = user === undefined ? undefined : (user?.id ?? null);
  const [mandateCheck, setMandateCheck] = useState<{ userId: number | null; isEmpty: boolean }>();

  useEffect(() => {
    // The API identifies the caller by the geopilot.auth cookie, so only ask once it is settled who is asking.
    if (userId === undefined) return;
    let isCurrent = true;
    fetchApi<MandateSummary[]>("/api/v1/mandate/summary")
      .then(mandates => mandates.length === 0)
      .catch(() => false)
      .then(isEmpty => {
        if (isCurrent) setMandateCheck({ userId, isEmpty });
      });
    return () => {
      isCurrent = false;
    };
  }, [fetchApi, userId]);

  // A result fetched before the user signed in or out is stale and must not block the upload.
  const hasNoMandate = mandateCheck?.isEmpty === true && mandateCheck.userId === userId;

  const deliveryStepErrors: Record<DeliveryStepEnum, DeliveryStepError[]> = useMemo(
    () => ({
      [DeliveryStepEnum.Files]: [
        { status: 400, errorKey: "validationErrorFileMalformed" },
        { status: 413, errorKey: "validationErrorFileTooLarge" },
        { status: 500, errorKey: "validationErrorUnexpected" },
      ],
      [DeliveryStepEnum.Mandate]: [
        { status: 400, errorKey: "validationErrorRequestMalformed" },
        { status: 404, errorKey: "validationErrorCannotFind" },
        { status: 500, errorKey: "validationErrorUnexpected" },
      ],
      [DeliveryStepEnum.Processing]: [
        { status: 404, errorKey: "validationErrorCannotFind" },
        { status: 500, errorKey: "validationErrorUnexpected" },
      ],
      [DeliveryStepEnum.Delivery]: [
        { status: 400, errorKey: "deliveryErrorMalformedRequest" },
        { status: 401, errorKey: "deliveryErrorUnauthorized" },
        { status: 404, errorKey: "deliveryErrorNoValidationFound" },
        { status: 500, errorKey: "deliveryErrorUnexpected" },
      ],
    }),
    [],
  );

  // Update steps depending on if user is logged in or not
  useEffect(() => {
    setSteps(prevSteps =>
      getSteps(prevSteps, user != null && selectedMandate != null && selectedMandate.allowDelivery),
    );
  }, [user, selectedMandate]);

  useEffect(() => {
    fetchApi<UploadSettingsResponse>("/api/v2/upload").then(setUploadSettings);
  }, [fetchApi]);

  const isActiveStep = (step: DeliveryStepEnum) => {
    const stepKeys = Array.from(steps.keys());
    return activeStep === stepKeys.indexOf(step);
  };

  const setStepStatus = useCallback(
    (key: DeliveryStepEnum, state: DeliveryStepState | undefined, messages?: (TranslationKey | LocalizedText)[]) => {
      setSteps(prevSteps => {
        const newSteps = new Map(prevSteps);
        const step = newSteps.get(key);
        if (step) {
          step.state = state;
          step.messages = messages;
        }
        return newSteps;
      });
    },
    [],
  );

  const addFiles = useCallback((newFiles: File[]) => {
    setSelectedFiles(prev => {
      const existingNames = new Set(prev.map(f => f.name));
      const uniqueNewFiles = newFiles.filter(f => !existingNames.has(f.name));
      return [...prev, ...uniqueNewFiles];
    });
    setFileUploadStatus(prev => {
      const next = new Map(prev);
      newFiles.forEach(f => {
        if (!next.has(f.name)) {
          next.set(f.name, { state: "neutral" });
        }
      });
      return next;
    });
  }, []);

  const removeFile = useCallback((file: File) => {
    setSelectedFiles(prev => prev.filter(f => f.name !== file.name));
    setFileUploadStatus(prev => {
      const next = new Map(prev);
      next.delete(file.name);
      return next;
    });
  }, []);

  const continueToNextStep = useCallback(() => {
    setAbortControllers([]);
    setLastCompletedStep(completed => Math.max(completed, activeStep));
    if (activeStep < steps.size - 1) {
      setActiveStep(activeStep + 1);
    }
  }, [activeStep, steps]);

  /**
   * Beyond the steps the user has worked through, a step can be opened once a result has enabled it. That is
   * how the delivery step opens up while the processing step is still the active one.
   */
  const canOpenStep = useCallback(
    (index: number) => {
      if (index < 0 || index >= steps.size) return false;
      if (index <= lastCompletedStep + 1) return true;
      return Array.from(steps.values())[index]?.state === DeliveryStepState.Enabled;
    },
    [lastCompletedStep, steps],
  );

  const openCompletedOrNextStep = useCallback(
    (index: number) => {
      if (!canOpenStep(index)) return false;

      setActiveStep(index);
      setLastCompletedStep(completed => Math.max(completed, index - 1));
      return true;
    },
    [canOpenStep],
  );

  const handleApiError = useCallback(
    (error: ApiError, key: DeliveryStepEnum) => {
      if (error && error.message && !error.message.includes("AbortError")) {
        setStepStatus(key, DeliveryStepState.Error, [
          deliveryStepErrors[key].find(stepError => stepError.status === error.status)?.errorKey ||
            (error.message as TranslationKey),
        ]);
      }
    },
    [deliveryStepErrors, setStepStatus],
  );

  const onUploadComplete = (id: string) => {
    setUploadId(id);
    setSteps(prevSteps => {
      const newSteps = new Map(prevSteps);
      const step = newSteps.get(DeliveryStepEnum.Files);
      if (step) {
        step.labelAddition = selectedFiles.map(f => f.name).join("\n");
      }
      return newSteps;
    });
    continueToNextStep();
  };

  const setFileStatus = (fileName: string, status: FileUploadStatus) => {
    setFileUploadStatus(prev => {
      const next = new Map(prev);
      next.set(fileName, status);
      return next;
    });
  };

  const uploadFile = () => {
    if (selectedFiles.length === 0) return;

    const abortController = new AbortController();
    setAbortControllers(prevControllers => [...(prevControllers || []), abortController]);
    setIsLoading(true);

    selectedFiles.forEach(f => setFileStatus(f.name, { state: "uploading" }));

    uploadFiles(selectedFiles, abortController.signal)
      .then(onUploadComplete)
      .catch((error: ApiError) => {
        if (abortController.signal.aborted) return;
        handleApiError(error, DeliveryStepEnum.Files);
        selectedFiles.forEach(f => setFileStatus(f.name, { state: "error", error: error.message }));
      })
      .finally(() => {
        if (abortController.signal.aborted) return;
        setIsLoading(false);
        setFileUploadStatus(prev => {
          const next = new Map(prev);
          next.forEach((status, key) => {
            if (status.state === "uploading") {
              next.set(key, { state: "completed" });
            }
          });
          return next;
        });
      });
  };

  /**
   * Asks again later while geopilot cannot be reached, as while it restarts, and says so in the processing step, for at
   * most fifteen minutes after the first failure. Gives up on any other error and once they have passed.
   */
  const retryWhileUnreachable = (
    error: unknown,
    outage: Outage | undefined,
    retry: (outage: Outage) => void,
    giveUp: () => void,
  ) => {
    const since = outage?.since ?? Date.now();
    if (isUnreachableError(error) && Date.now() - since < unreachableGiveUpAfterMs) {
      const delay = nextUnreachableDelay(outage?.delay);
      setStepStatus(DeliveryStepEnum.Processing, undefined, ["processingUnreachableNotice"]);
      setTimeout(() => retry({ since, delay }), delay);
    } else {
      giveUp();
    }
  };

  const pollProcessingStatusUntilFinished = (run: ProcessingRun, abortController: AbortController, outage?: Outage) => {
    fetchApi<ProcessingJobResponse>(`/api/v2/processing/${run.jobId}`, {
      method: "GET",
      signal: abortController.signal,
    })
      .then(response => {
        const job = normalizeProcessingJob(response);
        setProcessingResponse(job);
        if (outage) {
          // geopilot answers again, so the notice goes back to saying why the processing was rerun, if it was.
          setStepStatus(DeliveryStepEnum.Processing, undefined, run.reruns > 0 ? ["processingRerunNotice"] : undefined);
        }
        if (job.state === StepState.Pending || job.state === StepState.Running) {
          setTimeout(() => pollProcessingStatusUntilFinished(run, abortController), 2000);
        } else if (isCancelledByShutdown(job) && run.reruns < maxReruns) {
          rerunProcessing(run, abortController);
        } else {
          setIsProcessing(false);

          // The processing node carries the outcome of the run, the delivery node reflects deliverability.
          if (isProcessingDeliverable(job)) {
            if (job.state === StepState.Warning) {
              const warningMessages = getConditionMessages(job.steps, StepState.Warning);
              setStepStatus(DeliveryStepEnum.Processing, DeliveryStepState.Warning, warningMessages);
            } else {
              setStepStatus(DeliveryStepEnum.Processing, DeliveryStepState.Success);
            }
            setStepStatus(DeliveryStepEnum.Delivery, DeliveryStepState.Enabled);
          } else if (job.state === StepState.DeliveryRestriction) {
            const restrictionMessages = getConditionMessages(job.steps, StepState.DeliveryRestriction);
            setStepStatus(DeliveryStepEnum.Processing, DeliveryStepState.DeliveryRestriction, restrictionMessages);
            setStepStatus(DeliveryStepEnum.Delivery, DeliveryStepState.Skipped, ["deliveryBlocked"]);
          } else {
            const errorMessages = getConditionMessages(job.steps, StepState.Error);
            const messages = job.failureNotice ? [...errorMessages, job.failureNotice] : errorMessages;
            setStepStatus(
              DeliveryStepEnum.Processing,
              DeliveryStepState.Error,
              messages.length > 0
                ? messages
                : [job.state === StepState.Cancelled ? "stepStateCancelled" : "stepStateFailed"],
            );
          }
        }
      })
      .catch((error: ApiError) => {
        if (abortController.signal.aborted) return;
        retryWhileUnreachable(
          error,
          outage,
          next => pollProcessingStatusUntilFinished(run, abortController, next),
          () => handleApiError(error, DeliveryStepEnum.Processing),
        );
      });
  };

  // The shutdown cancelled the job, not its data, so a new job starts with the same upload and mandate.
  const rerunProcessing = (run: ProcessingRun, abortController: AbortController, outage?: Outage) => {
    fetchApi<ProcessingJobResponse>("/api/v2/processing", {
      method: "POST",
      body: JSON.stringify({ mandateId: run.mandateId, uploadId: run.uploadId } satisfies StartJobRequest),
      signal: abortController.signal,
    })
      .then(response => {
        setJobId(response.jobId);
        setProcessingResponse(normalizeProcessingJob(response));
        setStepStatus(DeliveryStepEnum.Processing, undefined, ["processingRerunNotice"]);
        pollProcessingStatusUntilFinished({ ...run, jobId: response.jobId, reruns: run.reruns + 1 }, abortController);
      })
      .catch((error: unknown) => {
        if (abortController.signal.aborted) return;
        retryWhileUnreachable(
          error,
          outage,
          next => rerunProcessing(run, abortController, next),
          () => {
            // An expired upload, a faster second tab or a long outage: the processing stays cancelled.
            setIsProcessing(false);
            setStepStatus(DeliveryStepEnum.Processing, DeliveryStepState.Error, ["stepStateCancelled"]);
          },
        );
      });
  };

  // Stays on the mandate step until the job is accepted, so the processing step opens with its steps loaded.
  const startProcessing = (mandate: MandateSummary) => {
    if (!uploadId || isLoading) return;

    setStepStatus(DeliveryStepEnum.Mandate, undefined);
    setIsLoading(true);
    setProcessingStarted(true);

    const abortController = new AbortController();
    setAbortControllers(prevControllers => [...(prevControllers || []), abortController]);

    const startJobRequest: StartJobRequest = {
      mandateId: mandate.id,
      uploadId,
    };

    fetchApi<ProcessingJobResponse>("/api/v2/processing", {
      method: "POST",
      body: JSON.stringify(startJobRequest),
      signal: abortController.signal,
    })
      .then(response => {
        setSteps(prevSteps => {
          const newSteps = new Map(prevSteps);
          const step = newSteps.get(DeliveryStepEnum.Mandate);
          if (step) {
            step.labelAddition = localized(mandate.name);
          }
          return newSteps;
        });
        setSelectedMandate(mandate);
        setJobId(response.jobId);
        setProcessingResponse(normalizeProcessingJob(response));
        setIsLoading(false);
        setIsProcessing(true);
        continueToNextStep();
        // continueToNextStep clears the controllers; registered again so a reset still aborts the polling.
        setAbortControllers(prevControllers => [...prevControllers, abortController]);
        pollProcessingStatusUntilFinished({ ...startJobRequest, jobId: response.jobId, reruns: 0 }, abortController);
      })
      .catch((error: ApiError) => {
        setIsLoading(false);
        handleApiError(error, DeliveryStepEnum.Mandate);
      });
  };

  const submitDelivery = (data: DeliverySubmitData) => {
    setIsLoading(true);
    setSubmittedData(data);
    if (steps.get(DeliveryStepEnum.Delivery)?.state === StepState.Error) {
      setStepStatus(DeliveryStepEnum.Delivery, undefined);
    }
    const abortController = new AbortController();
    setAbortControllers(prevControllers => [...(prevControllers || []), abortController]);
    fetchApi("/api/v1/delivery", {
      method: "POST",
      body: JSON.stringify({
        ...data,
        jobId: jobId!,
      } satisfies DeliveryRequest),
      signal: abortController.signal,
    })
      .then(() => {
        setStepStatus(DeliveryStepEnum.Delivery, StepState.Success);
        continueToNextStep();
      })
      .catch((error: ApiError) => {
        handleApiError(error, DeliveryStepEnum.Delivery);
      })
      .finally(() => setIsLoading(false));
  };

  const resetDelivery = useCallback(() => {
    abortControllers.forEach(controller => controller.abort());
    setAbortControllers([]);
    setIsLoading(false);
    setIsProcessing(false);
    setProcessingStarted(false);
    setSelectedFiles([]);
    setFileUploadStatus(new Map());
    setSelectedMandate(undefined);
    setUploadId(undefined);
    setJobId(undefined);
    setProcessingResponse(undefined);
    setActiveStep(0);
    setLastCompletedStep(-1);
    setSteps(prevSteps => {
      const newSteps = new Map(prevSteps);
      newSteps.forEach(step => {
        step.labelAddition = undefined;
        step.state = undefined;
        step.messages = undefined;
      });
      return newSteps;
    });
    setSubmittedData(undefined);
  }, [abortControllers]);

  // Reset delivery when user changes AFTER processing was already started.
  // An unknown user (undefined) that becomes known is the same person, not a change.
  useEffect(() => {
    const userWasKnown = prevUserRef.current !== undefined;
    if (processingStarted && userWasKnown && user?.id !== prevUserRef.current?.id) {
      resetDelivery();
    }
    prevUserRef.current = user;
  }, [user, resetDelivery, processingStarted]);

  // Leaving the wizard aborts its requests as a reset does: nobody follows the polling or a rerun anymore.
  const abortControllersRef = useRef(abortControllers);
  useEffect(() => {
    abortControllersRef.current = abortControllers;
  }, [abortControllers]);
  useEffect(() => () => abortControllersRef.current.forEach(controller => controller.abort()), []);

  return (
    <DeliveryContext.Provider
      value={{
        steps,
        lastCompletedStep,
        activeStep,
        canOpenStep,
        isActiveStep,
        setStepStatus,
        selectedFiles,
        addFiles,
        removeFile,
        fileUploadStatus,
        selectedMandate,
        uploadId,
        jobId,
        uploadSettings,
        processingResponse,
        isLoading,
        isProcessing,
        uploadFile,
        startProcessing,
        submitDelivery,
        resetDelivery,
        continueToNextStep,
        openCompletedOrNextStep,
        submittedData,
        hasNoMandate,
      }}>
      {children}
    </DeliveryContext.Provider>
  );
};
