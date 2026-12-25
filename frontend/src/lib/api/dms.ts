import { api } from "../api"
import { type PublicUserDto } from "./auth"

export interface DirectMessageChannelDto {
  id: string
  createdAt: string
  lastMessageAt?: string
  otherUser: PublicUserDto
  lastMessage?: DirectMessageDto
  unreadCount: number
}

export interface DirectMessageDto {
  id: string
  channelId: string
  senderId: string
  content: string
  createdAt: string
  editedAt?: string
  isDeleted: boolean
  sender: PublicUserDto
}

export interface SendDirectMessageDto {
  content: string
}

export interface UpdateDirectMessageDto {
  content: string
}

export const DM_PAGE_SIZE = 50

export const dmsApi = {
  /**
   * Get all DM channels for the current user
   */
  getDMs: async (): Promise<DirectMessageChannelDto[]> => {
    const response = await api.get<DirectMessageChannelDto[]>("/dms")
    return response.data
  },

  /**
   * Get a specific DM channel by ID
   */
  getDMById: async (dmId: string): Promise<DirectMessageChannelDto> => {
    const response = await api.get<DirectMessageChannelDto>(`/dms/${dmId}`)
    return response.data
  },

  /**
   * Create or get a DM channel with a specific user
   */
  createOrGetDM: async (userId: string): Promise<DirectMessageChannelDto> => {
    const response = await api.post<DirectMessageChannelDto>(`/dms/users/${userId}`)
    return response.data
  },

  /**
   * Get the latest messages of a DM channel, or the ones older than the message `before`
   */
  getDMMessages: async (
    dmId: string,
    before?: string,
    pageSize: number = DM_PAGE_SIZE
  ): Promise<DirectMessageDto[]> => {
    const response = await api.get<DirectMessageDto[]>(`/dms/${dmId}/messages`, {
      params: { pageSize, before },
    })
    return response.data
  },

  /**
   * Send a message in a DM channel
   */
  sendDMMessage: async (
    dmId: string,
    content: string
  ): Promise<DirectMessageDto> => {
    const response = await api.post<DirectMessageDto>(`/dms/${dmId}/messages`, {
      content,
    })
    return response.data
  },

  /**
   * Edit a direct message
   */
  editDMMessage: async (
    dmId: string,
    messageId: string,
    content: string
  ): Promise<DirectMessageDto> => {
    const response = await api.put<DirectMessageDto>(
      `/dms/${dmId}/messages/${messageId}`,
      { content }
    )
    return response.data
  },

  /**
   * Delete a direct message
   */
  deleteDMMessage: async (dmId: string, messageId: string): Promise<void> => {
    await api.delete(`/dms/${dmId}/messages/${messageId}`)
  },

  /**
   * Mark a DM channel as read
   */
  markDMAsRead: async (dmId: string, messageId?: string): Promise<void> => {
    const params = messageId ? { messageId } : {}
    await api.post(`/dms/${dmId}/mark-read`, null, { params })
  },
}

