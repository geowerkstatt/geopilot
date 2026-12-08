import { FC, Fragment, useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { Link as RouterLink, useLocation, useNavigate, useParams } from "react-router-dom";
import { Box, CircularProgress, Link, Stack, Typography } from "@mui/material";
import { ApiError } from "../../../api/apiInterfaces";
import { DeliveryDetailResponse, DeliveryReactionResponse, ReactionKind, ReactionState } from "../../../api/generated";
import { AdminDetailHeader } from "../../../components/adminDetailHeader.tsx";
import { Button } from "../../../components/buttons.tsx";
import { useCapabilities } from "../../../components/capabilities/capabilitiesInterface.ts";
import { ReactionsTable } from "../../../components/reactionsTable.tsx";
import { GeopilotBox } from "../../../components/styledComponents.ts";
import { UserOrClientLabel } from "../../../components/userOrClientLabel.tsx";
import { useDeleteDelivery } from "../../../hooks/useDeleteDelivery.ts";
import useFetch from "../../../hooks/useFetch.ts";
import { useLocalized } from "../../../hooks/useLocalized.ts";
import { useReloadCount } from "../../../hooks/useReloadCount.ts";
import { listQueryOf } from "../listQuery.ts";
import { formatMetadataValue } from "./metadataValue.ts";
import { SummaryField } from "./summaryField.tsx";

const overviewPath = "/admin/deliveries";

const formatTime = (value: string) => new Date(value).toLocaleString();

/** A delivery with what was delivered and how far its reactions got. */
export const DeliveryDetail: FC = () => {
  const { t } = useTranslation();
  const { id } = useParams<{ id: string }>();
  const navigate = useNavigate();
  const location = useLocation();
  const { fetchApi } = useFetch();
  const { localized } = useLocalized();
  const { machineDeliveryEnabled, hasMachineClients } = useCapabilities();
  const confirmDelete = useDeleteDelivery();
  const [loaded, setLoaded] = useState<DeliveryDetailResponse>();
  // The address whose last load failed. Failing again shows no further message, so messages do not pile up while the
  // page keeps loading; after a load that succeeds, or when another delivery loads, a failure shows again.
  const failedUrl = useRef<string | undefined>(undefined);
  // Each retry loads the delivery again.
  const [retryCount, setRetryCount] = useState(0);

  // Back shows the list with the filters and page it was left with, also by way of the precursor; opened from anywhere
  // else, the whole list.
  const listQuery = listQueryOf(location.state);
  const goToList = () => navigate({ pathname: overviewPath, search: listQuery });

  // From a delivery to its precursor the page stays mounted, so the previous delivery must not show meanwhile.
  const delivery = loaded?.id === Number(id) ? loaded : undefined;

  // While a reaction waits or runs, the page loads the delivery again to show how far it got.
  const reactionsOpen = !!delivery?.reactions.some(
    reaction => reaction.state === ReactionState.Pending || reaction.state === ReactionState.Running,
  );
  const reloadCount = useReloadCount(reactionsOpen, loaded);

  useEffect(() => {
    // An answer that arrives after the page moved on, to the precursor or a newer load, is dropped.
    let current = true;
    const url = `/api/v1/delivery/${id}`;
    fetchApi<DeliveryDetailResponse>(url, {
      errorMessageLabel: failedUrl.current === url ? undefined : "deliveryLoadingError",
    })
      .then(response => {
        if (current) {
          failedUrl.current = undefined;
          setLoaded(response);
        }
      })
      .catch((error: unknown) => {
        if (!current) {
          return;
        }
        // useFetch has shown why, unless it already did for the previous load (failedUrl). A delivery already shown
        // stays, as a new object so that the page loads it again later while reactions are open; a delivery deleted
        // meanwhile is not loaded again.
        failedUrl.current = url;
        const deleted = error instanceof ApiError && error.status === 404;
        if (!deleted) {
          setLoaded(previous => previous && { ...previous });
        }
      });
    return () => {
      current = false;
    };
  }, [fetchApi, id, reloadCount, retryCount]);

  const retryReaction = (reaction: DeliveryReactionResponse) =>
    fetchApi(`/api/v1/delivery/${id}/reactions/${reaction.reactionId}/reset`, {
      method: "POST",
      errorMessageLabel: "reactionRetryError",
    })
      // The reloaded reaction shows that the retry worked.
      .then(() => setRetryCount(count => count + 1))
      // useFetch has shown why; the retry can be repeated.
      .catch(() => undefined);

  if (!delivery) {
    return (
      <Stack>
        <AdminDetailHeader backLabel="backToDeliveries" onBack={goToList} />
        <Stack sx={{ flex: "1 0 0", justifyContent: "center", alignItems: "center", height: "100%" }}>
          <CircularProgress />
        </Stack>
      </Stack>
    );
  }

  // Only a forwarded delivery is in the STAC catalog, and only then can its files be downloaded.
  const stacItem = delivery.stacItem;
  const forwardedTo = delivery.reactions
    .filter(reaction => reaction.kind === ReactionKind.Transfer && reaction.state === ReactionState.Done)
    .map(reaction => localized(reaction.displayName ?? undefined, reaction.reactionId));

  // Without machine delivery the pages of the machine clients are not routed, so the name of a client says that
  // in place of a link. Not where hasMachineClients is false: then the capabilities could not be read.
  const supplierPath =
    delivery.deliveredByUserId != null
      ? `/admin/users/${delivery.deliveredByUserId}`
      : delivery.deliveredByClientId != null && machineDeliveryEnabled
        ? `/admin/machine-clients/${delivery.deliveredByClientId}`
        : undefined;
  const supplierName =
    delivery.deliveredByClientId != null && hasMachineClients && !machineDeliveryEnabled
      ? t("machineClientWithoutMachineDelivery", { name: delivery.deliveredByName })
      : delivery.deliveredByName;

  return (
    <Stack>
      <AdminDetailHeader backLabel="backToDeliveries" onBack={goToList} id={delivery.id} />
      <GeopilotBox>
        <Typography variant="h3" sx={{ marginTop: 0, marginBottom: 0 }}>
          {t("summary")}
        </Typography>
        <Box sx={{ display: "grid", gridTemplateColumns: { xs: "1fr", md: "1fr 1fr" }, gap: 2 }}>
          <SummaryField label="deliveryDate">{formatTime(delivery.date)}</SummaryField>
          <SummaryField label="deliveredBy">
            <UserOrClientLabel
              userOrClient={{
                machineClientId: delivery.deliveredByClientId,
                name: supplierName,
              }}
              path={supplierPath}
            />
          </SummaryField>
          <SummaryField label="mandate">
            <Link component={RouterLink} to={`/admin/mandates/${delivery.mandate.id}`}>
              {localized(delivery.mandate.name)}
            </Link>
          </SummaryField>
          {delivery.precursorDelivery && (
            <SummaryField label="precursor">
              <Link
                component={RouterLink}
                to={`${overviewPath}/${delivery.precursorDelivery.id}`}
                state={location.state}>
                {`${delivery.precursorDelivery.id} (${formatTime(delivery.precursorDelivery.date)})`}
              </Link>
            </SummaryField>
          )}
          {delivery.partial != null && (
            <SummaryField label="partialDelivery">{t(delivery.partial ? "yes" : "no")}</SummaryField>
          )}
          <SummaryField label="jobId">
            <Link component={RouterLink} to={`/admin/recordings/${delivery.jobId}`} data-cy="showRecording">
              {delivery.jobId}
            </Link>
          </SummaryField>
          <SummaryField label="files">
            {delivery.files.map((file, index) => (
              <Fragment key={file.id}>
                {index > 0 && ", "}
                {stacItem ? (
                  <Link href={`/api/v1/delivery/assets/${file.id}`} download>
                    {file.fileName}
                  </Link>
                ) : (
                  file.fileName
                )}
              </Fragment>
            ))}
          </SummaryField>
          <SummaryField label="stacBrowser">
            {stacItem ? (
              // The STAC browser names its pages by the path from the folder of its catalog, /api/stac.
              <Link
                href={`/browser/stac/collections/${stacItem.collectionId}/items/${stacItem.itemId}`}
                target="_blank"
                rel="noopener">
                {stacItem.itemId}
              </Link>
            ) : (
              t("stacItemAfterForwarding")
            )}
          </SummaryField>
          {delivery.comment && (
            <SummaryField label="comment" wide>
              {delivery.comment}
            </SummaryField>
          )}
          {delivery.metadata.map(field => {
            const text = formatMetadataValue(field, localized);
            return (
              text !== undefined && (
                <SummaryField
                  key={field.id}
                  label={<>{localized(field.title, field.id)}</>}
                  dataCy={`summary-metadata-${field.id}`}>
                  {text}
                </SummaryField>
              )
            );
          })}
        </Box>
      </GeopilotBox>
      {delivery.reactions.length > 0 && (
        <GeopilotBox>
          <Typography variant="h3" sx={{ marginTop: 0 }}>
            {t("reactions")}
          </Typography>
          <ReactionsTable reactions={delivery.reactions} forwarded={!!stacItem} onRetry={retryReaction} />
        </GeopilotBox>
      )}
      <Stack direction="row">
        <Button
          variant="outlined"
          color="error"
          label="delete"
          onClick={() =>
            confirmDelete(delivery.id, forwardedTo, deleted => {
              if (deleted) {
                goToList();
              }
            })
          }
        />
      </Stack>
    </Stack>
  );
};
