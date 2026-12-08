import { FC } from "react";
import { useTranslation } from "react-i18next";
import { Link as RouterLink } from "react-router-dom";
import PersonOutlinedIcon from "@mui/icons-material/PersonOutlined";
import SmartToyOutlinedIcon from "@mui/icons-material/SmartToyOutlined";
import { Link, Stack, Typography } from "@mui/material";
import { useCapabilities } from "./capabilities/capabilitiesInterface.ts";

interface UserOrClientLabelProps {
  /** A machine client when `machineClientId` is set, a user otherwise. */
  userOrClient?: { name: string; machineClientId?: number | null } | null;
  /** Where the name links to; without it the name is plain text. */
  path?: string;
  /** Shows the icon whatever the capabilities say, for pages outside the administration, which cannot read them. */
  showIcon?: boolean;
}

/**
 * Who delivered or started a run, or "anonymous". Where a machine client is registered, an icon tells a user
 * from a machine client.
 */
export const UserOrClientLabel: FC<UserOrClientLabelProps> = ({ userOrClient, path, showIcon }) => {
  const { t } = useTranslation();
  const { hasMachineClients } = useCapabilities();

  if (!userOrClient) {
    return (
      <Typography component="span" variant="inherit" sx={{ color: "text.secondary" }}>
        {t("anonymous")}
      </Typography>
    );
  }

  const isMachineClient = userOrClient.machineClientId != null;
  const Icon = isMachineClient ? SmartToyOutlinedIcon : PersonOutlinedIcon;
  const kindLabel = t(isMachineClient ? "machineClient" : "user");
  return (
    <Stack
      component="span"
      direction="row"
      sx={{ alignItems: "center", gap: 1, minWidth: 0 }}
      data-cy={isMachineClient ? "userOrClient-machineClient" : "userOrClient-person"}>
      {(showIcon || hasMachineClients) && (
        <Icon fontSize="small" titleAccess={kindLabel} color="primary" sx={{ flexShrink: 0 }} />
      )}
      {path ? (
        <Link component={RouterLink} to={path} noWrap>
          {userOrClient.name}
        </Link>
      ) : (
        <Typography component="span" variant="inherit" noWrap>
          {userOrClient.name}
        </Typography>
      )}
    </Stack>
  );
};
