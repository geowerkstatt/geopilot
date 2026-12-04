import { FC } from "react";
import { useNavigate, useSearchParams } from "react-router-dom";
import { Box, Stack } from "@mui/material";
import { GridRowId } from "@mui/x-data-grid";
import { RecordingFilters } from "./recordingFilters.tsx";
import { RecordingGrid } from "./recordingGrid.tsx";
import {
  listQueryState,
  readRecordingSearchParams,
  RecordingFilterValues,
  toRecordingSearchParams,
} from "./recordingQuery.ts";

/** All recordings of the installation, newest first, paged and filtered on the server. */
export const Recordings: FC = () => {
  const navigate = useNavigate();
  // Filters and page live in the address, so going back from a run shows the same runs again.
  const [searchParams, setSearchParams] = useSearchParams();
  const { filters, page } = readRecordingSearchParams(searchParams);

  const openRecording = (jobId: GridRowId) =>
    navigate(`/admin/recordings/${jobId}`, { state: listQueryState(searchParams.toString()) });

  const changeFilters = (values: RecordingFilterValues) =>
    setSearchParams(toRecordingSearchParams(values, 0), { replace: true });

  const changePage = (newPage: number) => setSearchParams(toRecordingSearchParams(filters, newPage), { replace: true });

  return (
    <Stack sx={{ height: "100%" }}>
      <RecordingFilters values={filters} onChange={changeFilters} onJobIdEntered={openRecording} />
      <Box sx={{ flex: "1 1 0", minHeight: 0 }}>
        <RecordingGrid filters={filters} page={page} onPageChange={changePage} onSelect={openRecording} />
      </Box>
    </Stack>
  );
};
