import { FC } from "react";
import { useNavigate } from "react-router-dom";
import { Box, Stack } from "@mui/material";
import { GridRowId } from "@mui/x-data-grid";
import { useQueryStates } from "nuqs";
import { listQueryState } from "../listQuery.ts";
import { RecordingFilters } from "./recordingFilters.tsx";
import { RecordingGrid } from "./recordingGrid.tsx";
import {
  RecordingFilterValues,
  recordingSearchParams,
  recordingUrlKeys,
  serializeRecordingSearch,
} from "./recordingQuery.ts";

/** All recordings of the installation, newest first, paged and filtered on the server. */
export const Recordings: FC = () => {
  const navigate = useNavigate();
  // Filters and page live in the address, so going back from a run shows the same runs again.
  const [{ page, ...filters }, setSearch] = useQueryStates(recordingSearchParams, { urlKeys: recordingUrlKeys });

  const openRecording = (jobId: GridRowId) =>
    navigate(`/admin/recordings/${jobId}`, { state: listQueryState(serializeRecordingSearch({ page, ...filters })) });

  const changeFilters = (values: RecordingFilterValues) => setSearch({ ...values, page: 0 });

  const changePage = (newPage: number) => setSearch({ page: newPage });

  return (
    <Stack sx={{ height: "100%" }}>
      <RecordingFilters values={filters} onChange={changeFilters} onJobIdEntered={openRecording} />
      <Box sx={{ flex: "1 1 0", minHeight: 0 }}>
        <RecordingGrid filters={filters} page={page} onPageChange={changePage} onSelect={openRecording} />
      </Box>
    </Stack>
  );
};
