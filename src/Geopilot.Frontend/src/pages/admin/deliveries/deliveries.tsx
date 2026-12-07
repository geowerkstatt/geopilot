import { FC } from "react";
import { useNavigate } from "react-router-dom";
import { Box, Stack } from "@mui/material";
import { GridRowId } from "@mui/x-data-grid";
import { useQueryStates } from "nuqs";
import { listQueryState } from "../listQuery.ts";
import { DeliveryFilters } from "./deliveryFilters.tsx";
import { DeliveryGrid } from "./deliveryGrid.tsx";
import {
  DeliveryFilterValues,
  deliverySearchParams,
  deliveryUrlKeys,
  serializeDeliverySearch,
} from "./deliveryQuery.ts";

/** All deliveries of the installation with how far their reactions got, newest first, paged and filtered on the server. */
export const Deliveries: FC = () => {
  const navigate = useNavigate();
  // Filters, search and page live in the address, so going back from a delivery shows the same deliveries again.
  const [{ idPrefix, page, ...filters }, setSearch] = useQueryStates(deliverySearchParams, {
    urlKeys: deliveryUrlKeys,
  });

  const openDelivery = (deliveryId: GridRowId) =>
    navigate(`/admin/deliveries/${deliveryId}`, {
      state: listQueryState(serializeDeliverySearch({ idPrefix, page, ...filters })),
    });

  const changeSearch = (values: DeliveryFilterValues, searchedIdPrefix: string) =>
    setSearch({ ...values, idPrefix: searchedIdPrefix, page: 0 });

  const changePage = (newPage: number) => setSearch({ page: newPage });

  return (
    <Stack sx={{ height: "100%" }}>
      <DeliveryFilters values={filters} idPrefix={idPrefix} onChange={changeSearch} />
      <Box sx={{ flex: "1 1 0", minHeight: 0 }}>
        <DeliveryGrid
          filters={filters}
          idPrefix={idPrefix}
          page={page}
          onPageChange={changePage}
          onSelect={openDelivery}
        />
      </Box>
    </Stack>
  );
};
