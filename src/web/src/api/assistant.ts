// AI assistant (December 2026), phase 1: read-only questions on the register data.
// Endpoints: GET assistant/status, POST assistant/ask, GET/PUT admin/assistant-settings.
import type { Id, Role } from './types';

export interface AssistantChatMessage {
  role: 'user' | 'assistant';
  content: string;
}

export interface AssistantCitation {
  contractId: Id;
  contractNo: string;
  title: string;
  counterparty: string;
}

export interface AssistantAnswer {
  answer: string;
  /** Contracts the answer is based on; each one the caller can open. */
  citations: AssistantCitation[];
  /** null when there is no daily limit. */
  remainingToday: number | null;
  /** 'Rules' (test mode, no AI service) or 'AzureOpenAI'. */
  provider: string;
}

export interface AssistantStatus {
  enabled: boolean;
  /** The caller's roles include one the assistant is turned on for. */
  allowed: boolean;
  dailyQuestionLimit: number;
  remainingToday: number | null;
  provider: string;
}

export interface AssistantSettings {
  enabled: boolean;
  /** Questions per user per day; 0 = no limit. */
  dailyQuestionLimit: number;
  roles: Role[];
}

export const ASSISTANT_TEST_PROVIDER = 'Rules';
