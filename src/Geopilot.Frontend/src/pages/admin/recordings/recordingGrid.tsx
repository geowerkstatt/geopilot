import { FC, useEffect, useMemo, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import VisibilityOutlinedIcon from "@mui/icons-material/VisibilityOutlined";
import { Tooltip } from "@mui/material";
import {
  GridActionsCell,
  GridActionsCellItem,
  GridColDef,
  GridPaginationModel,
  GridRenderCellParams,
  GridRowId,
} from "@mui/x-data-grid";
import { RecordingOutcomeKind, RecordingPageResponse, RecordingSummaryResponse } from "../../../api/generated";
import { useCapabilities } from "../../../components/capabilities/capabilitiesInterface.ts";
import GeopilotDataGrid from "../../../components/grids/geopilotDataGrid.tsx";
import { UserOrClientLabel } from "../../../components/userOrClientLabel.tsx";
import useFetch from "../../../hooks/useFetch.ts";
import { useLocalized } from "../../../hooks/useLocalized.ts";
import { useReloadCount } from "../../../hooks/useReloadCount.ts";
import { ProcessingStateLabel } from "./processingStateLabel.tsx";
import { RecordingDeliveryLabel } from "./recordingDeliveryLabel.tsx";
import { formatDuration } from "./recordingFormat.ts";
import { RecordingFilterValues, toRecordingQuery } from "./recordingQuery.ts";

type RecordingRow = RecordingSummaryResponse & { attemptCount: number };

// The most runs the API returns per page, fewer than the grid fits on a very tall screen.
const maxPageSize = 100;

interface RecordingGridProps {
  filters: RecordingFilterValues;
  page: number;
  onPageChange: (page: number) => void;
  onSelect: (jobId: GridRowId) => void;
}

/**
 * The page of recordings that match the filters, loaded again while it is shown. Its loads stay inside this grid, so
 * they do not render the filters again, which would clear what a person is typing into them.
 */
export const RecordingGrid: FC<RecordingGridProps> = ({ filters, page, onPageChange, onSelect }) => {
  const { t } = useTranslation();
  const { fetchApi } = useFetch();
  const { localized } = useLocalized();
  const { machineDeliveryEnabled } = useCapabilities();
  // The grid fits its page to its height like the other lists and reports the size once it has measured it. Until
  // then the size is 0, as in the grid itself, and nothing is loaded, so the list does not ask twice.
  const [pageSize, setPageSize] = useState(0);
  const [loaded, setLoaded] = useState<{ query: string; page?: RecordingPageResponse }>();
  // The address whose last load failed. Failing again shows no further message, so messages do not pile up while the
  // page keeps loading; after a load that succeeds, or when another page loads, a failure shows again.
  const failedUrl = useRef<string | undefined>(undefined);

  const query = toRecordingQuery(filters, page, Math.min(pageSize, maxPageSize));
  // Loading lasts until the answer to the current query is there, so no effect has to switch it on.
  const isLoading = loaded?.query !== query;
  // The page loads again while it is shown, so runs that end or start show without reloading the page.
  const reloadCount = useReloadCount(pageSize > 0 && !isLoading, loaded);

  useEffect(() => {
    if (pageSize === 0) {
      return;
    }
    let current = true;
    const url = `/api/v1/recording?${query}`;
    fetchApi<RecordingPageResponse>(url, {
      errorMessageLabel: failedUrl.current === url ? undefined : "recordingsLoadingError",
    })
      .then(response => {
        if (current) {
          failedUrl.current = undefined;
          setLoaded({ query, page: response });
        }
      })
      // useFetch has shown why, unless it already did for the previous load (failedUrl). Loading the shown page again
      // keeps it, as a new object so that it loads again later; otherwise an empty page ends the loading.
      .catch(() => {
        if (current) {
          failedUrl.current = url;
          setLoaded(previous => (previous?.query === query ? { ...previous } : { query }));
        }
      });
    return () => {
      current = false;
    };
  }, [fetchApi, query, pageSize, reloadCount]);

  const changePagination = (model: GridPaginationModel) => {
    setPageSize(model.pageSize);
    // The grid also reports a new page size when its height changes, possibly to the handler of an earlier render,
    // whose filters would undo the latest change.
    if (model.page !== page) {
      onPageChange(model.page);
    }
  };

  // New columns make the grid drop the widths a person dragged, so loading again must not make new ones.
  const columns = useMemo<GridColDef<RecordingRow>[]>(
    () => [
      {
        field: "startedAt",
        headerName: t("processingStarted"),
        type: "dateTime",
        valueGetter: (startedAt: string) => new Date(startedAt),
        width: 180,
      },
      {
        field: "startedBy",
        headerName: t("processedBy"),
        valueGetter: (_value, row) => row.startedBy?.name ?? t("anonymous"),
        flex: 0.5,
        minWidth: 200,
        display: "flex",
        renderCell: ({ row }: GridRenderCellParams<RecordingRow>) => <UserOrClientLabel userOrClient={row.startedBy} />,
      },
      {
        field: "mandate",
        headerName: t("mandate"),
        valueGetter: (_value, row) => (row.mandate ? localized(row.mandate.name) : ""),
        flex: 0.5,
        minWidth: 200,
      },
      {
        field: "terminalState",
        headerName: t("processingState"),
        flex: 0.6,
        minWidth: 260,
        display: "flex",
        renderCell: ({ row }: GridRenderCellParams<RecordingRow>) => (
          <ProcessingStateLabel
            state={row.terminalState}
            running={row.outcome.kind === RecordingOutcomeKind.Running}
            blockingSteps={row.outcome.blockingSteps}
            preflightFailed={row.outcome.preflightFailed}
          />
        ),
      },
      // Only a machine client sends the attempts of one delivery under one reference, so without them every run is one.
      ...(machineDeliveryEnabled
        ? [{ field: "attemptCount", headerName: t("attempts"), width: 100 } satisfies GridColDef<RecordingRow>]
        : []),
      {
        field: "outcome",
        headerName: t("delivery"),
        width: 160,
        display: "flex",
        renderCell: ({ row }: GridRenderCellParams<RecordingRow>) => <RecordingDeliveryLabel outcome={row.outcome} />,
      },
      {
        field: "duration",
        headerName: t("duration"),
        valueGetter: (_value, row) => formatDuration(row.startedAt, row.terminalAt) ?? t("durationOpen"),
        width: 120,
      },
      {
        field: "actions",
        type: "actions",
        headerName: "",
        flex: 0,
        resizable: false,
        cellClassName: "actions",
        renderCell: params => (
          <GridActionsCell {...params}>
            <GridActionsCellItem
              icon={
                <Tooltip title={t("showDetails")} key={`details-${params.id}`}>
                  <VisibilityOutlinedIcon data-cy="details" color="primary" />
                </Tooltip>
              }
              label={t("showDetails")}
              onClick={() => onSelect(params.id)}
            />
          </GridActionsCell>
        ),
      },
    ],
    [t, localized, machineDeliveryEnabled, onSelect],
  );

  return (
    <GeopilotDataGrid
      name="recordings"
      loading={isLoading}
      rows={(loaded?.page?.items ?? []).map(group => ({ ...group.latest, attemptCount: group.attemptCount }))}
      getRowId={row => row.jobId}
      columns={columns}
      paginationMode="server"
      rowCount={loaded?.page?.totalCount ?? 0}
      paginationModel={{ page, pageSize }}
      onPaginationModelChange={changePagination}
      disableColumnSorting
      disableColumnFilter
      onSelect={onSelect}
    />
  );
};
