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
import { DeliveryPageResponse, DeliveryResponse } from "../../../api/generated";
import GeopilotDataGrid from "../../../components/grids/geopilotDataGrid.tsx";
import { ReactionStateLabel } from "../../../components/grids/reactionStateLabel.tsx";
import { UserOrClientLabel } from "../../../components/userOrClientLabel.tsx";
import useFetch from "../../../hooks/useFetch.ts";
import { useLocalized } from "../../../hooks/useLocalized.ts";
import { useReloadCount } from "../../../hooks/useReloadCount.ts";
import { DeliveryFilterValues, toDeliveryQuery } from "./deliveryQuery.ts";

// The most deliveries the API returns per page, fewer than the grid fits on a very tall screen.
const maxPageSize = 100;

interface DeliveryGridProps {
  filters: DeliveryFilterValues;
  /** The beginning of the id the list is narrowed to, or an empty string. */
  idPrefix: string;
  page: number;
  onPageChange: (page: number) => void;
  onSelect: (deliveryId: GridRowId) => void;
}

/**
 * The page of deliveries that match the filters, with how far their reactions got, loaded again while it is shown. Its
 * loads stay inside this grid, so they do not render the filters again, which would clear what a person is typing.
 */
export const DeliveryGrid: FC<DeliveryGridProps> = ({ filters, idPrefix, page, onPageChange, onSelect }) => {
  const { t } = useTranslation();
  const { fetchApi } = useFetch();
  const { localized } = useLocalized();
  // The grid fits its page to its height and reports the size once it has measured it; until then nothing is loaded.
  const [pageSize, setPageSize] = useState(0);
  const [loaded, setLoaded] = useState<{ query: string; page?: DeliveryPageResponse }>();
  // The address whose last load failed. Failing again shows no further message, so messages do not pile up while the
  // page keeps loading; after a load that succeeds, or when another page loads, a failure shows again.
  const failedUrl = useRef<string | undefined>(undefined);
  // The list hands over a new handler whenever its address changes; the columns call the latest one, so that a new
  // page or filter does not make new columns.
  const onSelectRef = useRef(onSelect);
  useEffect(() => {
    onSelectRef.current = onSelect;
  }, [onSelect]);

  const query = toDeliveryQuery(filters, idPrefix, page, Math.min(pageSize, maxPageSize));
  // Loading lasts until the answer to the current query is there, so an answer to an older query never shows.
  const isLoading = loaded?.query !== query;
  // The page loads again while it is shown, so new deliveries and how far their reactions got show without reloading.
  const reloadCount = useReloadCount(pageSize > 0 && !isLoading, loaded);

  useEffect(() => {
    if (pageSize === 0) {
      return;
    }
    let current = true;
    const url = `/api/v1/delivery?${query}`;
    fetchApi<DeliveryPageResponse>(url, {
      errorMessageLabel: failedUrl.current === url ? undefined : "deliveriesLoadingError",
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
    // The grid also reports a new page size when its height changes; only the page goes into the address.
    if (model.page !== page) {
      onPageChange(model.page);
    }
  };

  // New columns make the grid drop the widths a person dragged, so loading again must not make new ones.
  const columns = useMemo<GridColDef<DeliveryResponse>[]>(
    () => [
      { field: "id", headerName: t("id"), width: 60 },
      {
        field: "date",
        headerName: t("deliveryDate"),
        type: "dateTime",
        valueGetter: (date: string) => new Date(date),
        width: 180,
      },
      {
        field: "deliveredByName",
        headerName: t("deliveredBy"),
        flex: 0.5,
        minWidth: 250,
        display: "flex",
        renderCell: ({ row }: GridRenderCellParams<DeliveryResponse>) => (
          <UserOrClientLabel userOrClient={{ name: row.deliveredByName, machineClientId: row.deliveredByClientId }} />
        ),
      },
      {
        field: "mandateName",
        headerName: t("mandate"),
        flex: 0.5,
        minWidth: 200,
        valueGetter: (_value, row) => localized(row.mandate.name),
      },
      {
        field: "forwardingState",
        headerName: t("forwarding"),
        width: 170,
        display: "flex",
        renderCell: ({ row }: GridRenderCellParams<DeliveryResponse>) =>
          row.forwardingState && <ReactionStateLabel state={row.forwardingState} />,
      },
      {
        field: "notificationState",
        headerName: t("notifications"),
        width: 190,
        display: "flex",
        renderCell: ({ row }: GridRenderCellParams<DeliveryResponse>) =>
          row.notificationState && <ReactionStateLabel state={row.notificationState} />,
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
              onClick={event => {
                // Otherwise the click reaches the row as well, which opens the page a second time.
                event.stopPropagation();
                onSelectRef.current(params.id);
              }}
            />
          </GridActionsCell>
        ),
      },
    ],
    [t, localized],
  );

  return (
    <GeopilotDataGrid
      name="deliveries"
      loading={isLoading}
      rows={loaded?.page?.items ?? []}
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
