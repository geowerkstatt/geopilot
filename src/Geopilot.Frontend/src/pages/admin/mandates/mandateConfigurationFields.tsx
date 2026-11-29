import { FC, useEffect, useState } from "react";
import { useFormContext } from "react-hook-form";
import { useTranslation } from "react-i18next";
import { MandateFormValues } from "../../../api/apiInterfaces.ts";
import { MachineClient, Organisation, PipelineSummary } from "../../../api/generated";
import { useCapabilities } from "../../../components/capabilities/capabilitiesInterface.ts";
import {
  FormAutocomplete,
  FormCheckbox,
  FormChipInput,
  FormColumnHalfWidth,
  FormContainer,
  FormContainerHalfWidth,
  FormInput,
} from "../../../components/form/form.ts";
import useFetch from "../../../hooks/useFetch.ts";
import PipelineFormSelect from "./pipelineFormSelect.tsx";

interface MandateConfigurationFieldsProps {
  mandate?: MandateFormValues;
  organisations?: Organisation[];
  pipelines?: PipelineSummary[];
}

const fileTypePattern = /^\.(\*|[a-z0-9]+)$/;

/**
 * Accepts "xtf" as readily as ".XTF": the period is optional and the value is stored in lower case, which is what
 * the mandate lookup compares against anyway. A bare "*" turns into the ".*" wildcard that accepts every format.
 */
const parseFileType = (input: string): string | undefined => {
  const trimmed = input.trim().toLowerCase();
  const withPeriod = trimmed.startsWith(".") ? trimmed : `.${trimmed}`;

  return fileTypePattern.test(withPeriod) ? withPeriod : undefined;
};

const MandateConfigurationFields: FC<MandateConfigurationFieldsProps> = ({ mandate, organisations, pipelines }) => {
  const { t } = useTranslation();
  const { fetchApi } = useFetch();
  const { trigger } = useFormContext();
  const { machineDeliveryEnabled } = useCapabilities();
  const [usedKeys, setUsedKeys] = useState<string[]>();
  const [machineClients, setMachineClients] = useState<MachineClient[]>();

  // Keys and machine clients belong to machine delivery: without it their endpoints do not exist.
  useEffect(() => {
    if (!machineDeliveryEnabled) return;

    fetchApi<string[]>("/api/v1/mandate/keys", { errorMessageLabel: "mandateKeysLoadingError" })
      .then(setUsedKeys)
      .catch(() => setUsedKeys([]));
    fetchApi<MachineClient[]>("/api/v1/machineclient", { errorMessageLabel: "machineClientsLoadingError" })
      .then(setMachineClients)
      .catch(() => setMachineClients([]));
  }, [fetchApi, machineDeliveryEnabled]);

  // The keys arrive after the first render, so a key typed in the meantime was checked against nothing.
  // Without machine delivery they never arrive and the field is not rendered, so this stays idle.
  useEffect(() => {
    if (usedKeys !== undefined) trigger("key");
  }, [usedKeys, trigger]);

  const validateUniqueKey = (value: string) => {
    // Trimmed like the backend does before it compares, so a stray space cannot pass here and still
    // collide once the server has normalized it. Optional chaining despite the typing: react-hook-form
    // hands a field the user never touched as undefined, and throwing here would abort the submit.
    const trimmed = value?.trim();
    if (trimmed && trimmed !== mandate?.key && usedKeys?.includes(trimmed)) {
      return t("mandateKeyNotUnique");
    }
    return true;
  };

  return (
    <>
      <FormContainer>
        <FormColumnHalfWidth>
          <PipelineFormSelect pipelines={pipelines} selected={mandate?.pipelineId ?? undefined} />
          <FormAutocomplete<Organisation>
            fieldName={"organisations"}
            label={"eligibleOrganisations"}
            required={false}
            values={organisations}
            selected={mandate?.organisations}
            linkTo={id => `/admin/organisations/${id}`}
            valueFormatter={org => ({
              id: org.id,
              primaryText: org.name,
              detailText: `${org.name} (ID: ${org.id})`,
            })}
          />
          {/* Consumers are machine clients, so the field goes with machine delivery; the server keeps the stored ones. */}
          {machineDeliveryEnabled && (
            <FormAutocomplete<MachineClient>
              fieldName={"consumers"}
              label={"consumers"}
              required={false}
              values={machineClients}
              selected={mandate?.consumers}
              linkTo={id => `/admin/machine-clients/${id}`}
              valueFormatter={client => ({
                id: client.id,
                primaryText: client.name,
                detailText: `${client.name} (ID: ${client.id})`,
              })}
            />
          )}
        </FormColumnHalfWidth>
        <FormColumnHalfWidth>
          <FormChipInput
            fieldName={"fileTypes"}
            label={"fileTypes"}
            required={true}
            selected={mandate?.fileTypes}
            parse={parseFileType}
            errorMessage="invalidFileExtension"
          />
        </FormColumnHalfWidth>
      </FormContainer>
      <FormContainer>
        <FormContainerHalfWidth>
          <FormCheckbox fieldName={"isPublic"} label={"allowPublicProcessing"} checked={mandate?.isPublic ?? false} />
        </FormContainerHalfWidth>
        <FormContainerHalfWidth>
          <FormCheckbox fieldName={"allowDelivery"} label={"allowDelivery"} checked={mandate?.allowDelivery ?? false} />
        </FormContainerHalfWidth>
      </FormContainer>
      {machineDeliveryEnabled && (
        <FormContainer>
          <FormInput
            label="mandateKey"
            fieldName="key"
            value={mandate?.key ?? ""}
            helperText={t("mandateKeyHelperText")}
            validate={validateUniqueKey}
          />
        </FormContainer>
      )}
    </>
  );
};

export default MandateConfigurationFields;
