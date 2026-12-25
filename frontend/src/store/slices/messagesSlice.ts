import {
  createSlice,
  createAsyncThunk,
  type PayloadAction,
} from "@reduxjs/toolkit";
import {
  messagesApi,
  type MessageDto,
  type CreateMessageDto,
  type UpdateMessageDto,
} from "@/lib/api/messages";

interface TypingUser {
  userId: string;
  username: string;
}

interface MessagesState {
  messagesByChannel: Record<string, MessageDto[]>;
  hasMoreByChannel: Record<string, boolean>;
  typingUsers: Record<string, TypingUser[]>; // channelId -> typing users array
  isLoading: boolean;
  error: string | null;
}

const initialState: MessagesState = {
  messagesByChannel: {},
  hasMoreByChannel: {},
  typingUsers: {},
  isLoading: false,
  error: null,
};

// Fetch the latest messages of a channel, or the ones older than the message `before`
export const fetchMessages = createAsyncThunk(
  "messages/fetchMessages",
  async (
    {
      channelId,
      before,
    }: { channelId: string; before?: string },
    { rejectWithValue }
  ) => {
    try {
      const result = await messagesApi.getMessages(channelId, before);
      return {
        channelId,
        messages: result.messages,
        hasMore: result.hasMore,
      };
    } catch (error: unknown) {
      const message = (error as { response?: { data?: { message?: string } } })?.response?.data?.message || "Failed to fetch messages";
      return rejectWithValue(message);
    }
  }
);

// Create message
export const createMessage = createAsyncThunk(
  "messages/createMessage",
  async (
    { channelId, data }: { channelId: string; data: CreateMessageDto },
    { rejectWithValue }
  ) => {
    try {
      return await messagesApi.createMessage(channelId, data);
    } catch (error: unknown) {
      const message = (error as { response?: { data?: { message?: string } } })?.response?.data?.message || "Failed to create message";
      return rejectWithValue(message);
    }
  }
);

// Update message
export const updateMessage = createAsyncThunk(
  "messages/updateMessage",
  async (
    {
      channelId,
      messageId,
      data,
    }: { channelId: string; messageId: string; data: UpdateMessageDto },
    { rejectWithValue }
  ) => {
    try {
      return await messagesApi.updateMessage(channelId, messageId, data);
    } catch (error: unknown) {
      const message = (error as { response?: { data?: { message?: string } } })?.response?.data?.message || "Failed to update message";
      return rejectWithValue(message);
    }
  }
);

// Delete message
export const deleteMessage = createAsyncThunk(
  "messages/deleteMessage",
  async (
    { channelId, messageId }: { channelId: string; messageId: string },
    { rejectWithValue }
  ) => {
    try {
      await messagesApi.deleteMessage(channelId, messageId);
      return { channelId, messageId };
    } catch (error: unknown) {
      const message = (error as { response?: { data?: { message?: string } } })?.response?.data?.message || "Failed to delete message";
      return rejectWithValue(message);
    }
  }
);

const messagesSlice = createSlice({
  name: "messages",
  initialState,
  reducers: {
    // Set messages (replace all)
    setMessages: (
      state,
      action: PayloadAction<{ channelId: string; messages: MessageDto[] }>
    ) => {
      const { channelId, messages } = action.payload;
      state.messagesByChannel[channelId] = messages;
    },
    // Add single message (from SignalR)
    addMessage: (
      state,
      action: PayloadAction<{ channelId: string; message: MessageDto }>
    ) => {
      const { channelId, message } = action.payload;
      if (!state.messagesByChannel[channelId]) {
        state.messagesByChannel[channelId] = [];
      }
      // Check if message already exists (avoid duplicates)
      const exists = state.messagesByChannel[channelId].some(
        (m) => m.id === message.id
      );
      if (!exists) {
        state.messagesByChannel[channelId].push(message);
      }
    },
    // Update message (from SignalR or edit)
    updateMessageState: (
      state,
      action: PayloadAction<{
        channelId: string;
        messageId: string;
        updates: Partial<MessageDto>;
      }>
    ) => {
      const { channelId, messageId, updates } = action.payload;
      const messages = state.messagesByChannel[channelId];
      if (messages) {
        const index = messages.findIndex((m) => m.id === messageId);
        if (index !== -1) {
          messages[index] = { ...messages[index], ...updates };
        }
      }
    },
    // Remove message (from SignalR or delete)
    removeMessage: (
      state,
      action: PayloadAction<{ channelId: string; messageId: string }>
    ) => {
      const { channelId, messageId } = action.payload;
      const messages = state.messagesByChannel[channelId];
      if (messages) {
        state.messagesByChannel[channelId] = messages.filter(
          (m) => m.id !== messageId
        );
      }
    },
    // Clear messages for a channel
    clearMessages: (state, action: PayloadAction<string>) => {
      const channelId = action.payload;
      delete state.messagesByChannel[channelId];
      delete state.hasMoreByChannel[channelId];
      delete state.typingUsers[channelId];
    },
    // Typing indicator
    addTypingUser: (
      state,
      action: PayloadAction<{ channelId: string; userId: string; username: string }>
    ) => {
      const { channelId, userId, username } = action.payload;
      if (!state.typingUsers[channelId]) {
        state.typingUsers[channelId] = [];
      }
      // Check if user is already in the list
      const existingIndex = state.typingUsers[channelId].findIndex(
        (u) => u.userId === userId
      );
      if (existingIndex === -1) {
        state.typingUsers[channelId].push({ userId, username });
      } else {
        // Update username if it changed
        state.typingUsers[channelId][existingIndex].username = username;
      }
    },
    removeTypingUser: (
      state,
      action: PayloadAction<{ channelId: string; userId: string }>
    ) => {
      const { channelId, userId } = action.payload;
      if (state.typingUsers[channelId]) {
        state.typingUsers[channelId] = state.typingUsers[channelId].filter(
          (u) => u.userId !== userId
        );
      }
    },
    clearTypingUsers: (state, action: PayloadAction<string>) => {
      const channelId = action.payload;
      delete state.typingUsers[channelId];
    },
    clearError: (state) => {
      state.error = null;
    },
  },
  extraReducers: (builder) => {
    builder
      // Fetch Messages
      .addCase(fetchMessages.pending, (state) => {
        state.isLoading = true;
        state.error = null;
      })
      .addCase(fetchMessages.fulfilled, (state, action) => {
        state.isLoading = false;
        const { channelId, messages, hasMore } = action.payload;
        const { before } = action.meta.arg;
        // Backend returns messages in descending order (newest first)
        // Reverse to get ascending order (oldest first, newest last)
        const fetched = [...messages].reverse();
        if (before) {
          const current = state.messagesByChannel[channelId] ?? [];
          // The list was reloaded in the meantime, these messages no longer connect to it
          if (current[0]?.id !== before) return;
          const knownIds = new Set(current.map((m) => m.id));
          state.messagesByChannel[channelId] = [
            ...fetched.filter((m) => !knownIds.has(m.id)),
            ...current,
          ];
        } else {
          state.messagesByChannel[channelId] = fetched;
        }
        state.hasMoreByChannel[channelId] = hasMore;
      })
      .addCase(fetchMessages.rejected, (state, action) => {
        state.isLoading = false;
        state.error = action.payload as string;
      })
      // Create Message
      .addCase(createMessage.pending, (state) => {
        state.isLoading = true;
        state.error = null;
      })
      .addCase(createMessage.fulfilled, (state, action) => {
        state.isLoading = false;
        const message = action.payload;
        if (!state.messagesByChannel[message.channelId]) {
          state.messagesByChannel[message.channelId] = [];
        }
        // Message will be added via SignalR ReceiveMessage event
        // This is just for optimistic update if needed
      })
      .addCase(createMessage.rejected, (state, action) => {
        state.isLoading = false;
        state.error = action.payload as string;
      })
      // Update Message
      .addCase(updateMessage.pending, (state) => {
        state.isLoading = true;
        state.error = null;
      })
      .addCase(updateMessage.fulfilled, (state) => {
        state.isLoading = false;
        // Message will be updated via SignalR MessageEdited event
      })
      .addCase(updateMessage.rejected, (state, action) => {
        state.isLoading = false;
        state.error = action.payload as string;
      })
      // Delete Message
      .addCase(deleteMessage.pending, (state) => {
        state.isLoading = true;
        state.error = null;
      })
      .addCase(deleteMessage.fulfilled, (state) => {
        state.isLoading = false;
        // Message will be removed via SignalR MessageDeleted event
      })
      .addCase(deleteMessage.rejected, (state, action) => {
        state.isLoading = false;
        state.error = action.payload as string;
      });
  },
});

export const {
  setMessages,
  addMessage,
  updateMessageState,
  removeMessage,
  clearMessages,
  addTypingUser,
  removeTypingUser,
  clearTypingUsers,
  clearError,
} = messagesSlice.actions;
export default messagesSlice.reducer;
