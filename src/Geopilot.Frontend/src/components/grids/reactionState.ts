import { DeliveryReactionResponse, ReactionState, SummedUpReactionState } from "../../api/generated";
import { TranslationKey } from "../../appInterfaces";

/** The state of a reaction, or of the reactions of one kind summed up, as the administration shows it. */
export type ShownReactionState = ReactionState | SummedUpReactionState;

/** The name of each state of a reaction. */
export const reactionStateLabelKey: Record<ShownReactionState, TranslationKey> = {
  [ReactionState.Pending]: "reactionStatePending",
  [SummedUpReactionState.Retrying]: "reactionStateRetrying",
  [ReactionState.Running]: "reactionStateRunning",
  [ReactionState.Done]: "reactionStateDone",
  [ReactionState.Error]: "reactionStateError",
  [ReactionState.Deleted]: "reactionStateDeleted",
};

/** The color each state of a reaction is shown in. */
export const reactionStateColor: Record<ShownReactionState, string> = {
  [ReactionState.Pending]: "primary.main",
  [SummedUpReactionState.Retrying]: "warning.main",
  [ReactionState.Running]: "primary.main",
  [ReactionState.Done]: "primary.main",
  [ReactionState.Error]: "error.main",
  [ReactionState.Deleted]: "primary.states.disabledBackground",
};

/** The state of the reaction as the list of deliveries counts it: retrying once an attempt failed and another follows. */
export const shownReactionState = (reaction: DeliveryReactionResponse): ShownReactionState =>
  reaction.state === ReactionState.Pending && reaction.attempts > 0 ? SummedUpReactionState.Retrying : reaction.state;
