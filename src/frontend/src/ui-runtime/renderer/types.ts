export interface ComponentEventPayload {
  event: string;
  payload: unknown;
  component_id: string;
  node_id?: string;
}

export interface ComponentErrorEventPayload {
  component_id: string;
  node_id?: string;
  message: string;
}
