import { useEffect, useRef, useState } from "react"
import { useParams } from "react-router-dom"
import { useAppSelector, useAppDispatch } from "@/store/hooks"
import { useSignalR } from "@/hooks/useSignalR"
import {
  addMessage,
  updateMessageState,
  removeMessage,
  addTypingUser,
  removeTypingUser,
  clearMessages,
  fetchMessages,
} from "@/store/slices/messagesSlice"
import { clearChannelUnread } from "@/store/slices/channelsSlice"
import { fetchUnreadMentionCount } from "@/store/slices/mentionsSlice"
import { MessageList } from "@/components/messages/MessageList"
import { MessageComposer } from "@/components/messages/MessageComposer"
import { TypingIndicator } from "@/components/messages/TypingIndicator"
import { MentionsPanel } from "@/components/messages/MentionsPanel"
import { Hash, Mic, Megaphone, Bell } from "lucide-react"
import { ChannelType } from "@/lib/api/channels"
import { Button } from "@/components/ui/button"
import type { MessageDto } from "@/lib/api/messages"
import { messagesApi } from "@/lib/api/messages"
import { VoiceRoom } from "@/components/voice"

export function ChannelView() {
  const { channelId } = useParams<{
    guildId: string
    channelId: string
  }>()
  const dispatch = useAppDispatch()
  const { channels } = useAppSelector((state) => state.channels)
  const { messagesByChannel } = useAppSelector((state) => state.messages)
  const { user } = useAppSelector((state) => state.auth)
  const { unreadCount } = useAppSelector((state) => state.mentions)
  const joinedChannelIdRef = useRef<string | undefined>(undefined)
  const [showMentionsPanel, setShowMentionsPanel] = useState(false)

  // Get current channel info
  const currentChannel = channels.find((c) => c.id === channelId)
  const isTextChannel = currentChannel?.type === ChannelType.Text || currentChannel?.type === ChannelType.Announcement

  // Fetch unread mention count on mount
  useEffect(() => {
    dispatch(fetchUnreadMentionCount())
    // Refresh every 30 seconds
    const interval = setInterval(() => {
      dispatch(fetchUnreadMentionCount())
    }, 30000)
    return () => clearInterval(interval)
  }, [dispatch])

  // Request browser notification permission on mount
  useEffect(() => {
    if ("Notification" in window && Notification.permission === "default") {
      Notification.requestPermission().catch(console.error)
    }
  }, [])

  // SignalR connection for ChatHub
  const { invoke: chatInvoke, on: chatOn, isConnected: isChatConnected } = useSignalR(
    "/hubs/chat",
    {
      onConnected: () => {
        console.log("Connected to ChatHub")
      },
      onDisconnected: () => {
        console.log("Disconnected from ChatHub")
      },
    }
  )

  // Join the channel's SignalR group (also adds the user to the guild group for voice events).
  // Groups belong to a connection, so this has to run again after every reconnect.
  useEffect(() => {
    if (!channelId || !isChatConnected) {
      return
    }

    let isCancelled = false

    const joinChannel = async () => {
      try {
        await chatInvoke("JoinChannel", channelId)
        if (isCancelled) return

        // Joining the same channel again means the connection dropped: load what we missed
        if (joinedChannelIdRef.current === channelId) {
          dispatch(fetchMessages({ channelId }))
        }
        joinedChannelIdRef.current = channelId
      } catch (error) {
        console.error("Failed to join channel:", error)
      }
    }

    joinChannel()

    return () => {
      isCancelled = true
      chatInvoke("LeaveChannel", channelId).catch(console.error)
    }
  }, [channelId, isChatConnected, chatInvoke, dispatch])

  // Drop the messages when leaving the channel, they go stale without live updates
  useEffect(() => {
    if (!channelId) return

    return () => {
      dispatch(clearMessages(channelId))
    }
  }, [channelId, dispatch])

  // SignalR event listeners
  useEffect(() => {
    if (!channelId || !isChatConnected) {
      return
    }

    // ReceiveMessage event
    const handleReceiveMessage = (message: MessageDto) => {
      if (message.channelId === channelId) {
        dispatch(addMessage({ channelId, message }))
      }
    }

    // MessageEdited event
    const handleMessageEdited = (message: MessageDto) => {
      if (message.channelId === channelId) {
        dispatch(
          updateMessageState({
            channelId,
            messageId: message.id,
            updates: message,
          })
        )
      }
    }

    // MessageDeleted event
    const handleMessageDeleted = (messageId: string) => {
      dispatch(removeMessage({ channelId, messageId }))
    }

    // UserTyping event
    const handleUserTyping = (data: { userId: string; username: string; channelId: string }) => {
      if (data.channelId === channelId) {
        // Don't show typing indicator for current user
        if (user?.id === data.userId) {
          return
        }
        dispatch(addTypingUser({ channelId, userId: data.userId, username: data.username }))
        // Remove typing indicator after 3 seconds (fallback if StopTyping is not called)
        setTimeout(() => {
          dispatch(removeTypingUser({ channelId, userId: data.userId }))
        }, 3000)
      }
    }

    // UserStoppedTyping event
    const handleUserStoppedTyping = (data: { userId: string; channelId: string }) => {
      if (data.channelId === channelId) {
        // Don't process for current user
        if (user?.id === data.userId) {
          return
        }
        dispatch(removeTypingUser({ channelId, userId: data.userId }))
      }
    }

    // UserMentioned event
    const handleUserMentioned = async (data: {
      mentionId: string
      messageId: string
      channelId: string
      authorId: string
      content: string
    }) => {
      // Refresh unread count
      dispatch(fetchUnreadMentionCount())

      // Optionally: Show browser notification
      if ("Notification" in window && Notification.permission === "granted") {
        new Notification("You were mentioned", {
          body: data.content.substring(0, 100),
          icon: "/favicon.ico",
        })
      }
    }

    // Error event
    const handleError = (message: string) => {
      console.error("ChatHub error:", message)
    }

    // Register event listeners
    const cleanupReceiveMessage = chatOn("ReceiveMessage", handleReceiveMessage)
    const cleanupMessageEdited = chatOn("MessageEdited", handleMessageEdited)
    const cleanupMessageDeleted = chatOn("MessageDeleted", handleMessageDeleted)
    const cleanupUserTyping = chatOn("UserTyping", handleUserTyping)
    const cleanupUserStoppedTyping = chatOn("UserStoppedTyping", handleUserStoppedTyping)
    const cleanupUserMentioned = chatOn("UserMentioned", handleUserMentioned)
    const cleanupError = chatOn("Error", handleError)

    // Cleanup
    return () => {
      cleanupReceiveMessage()
      cleanupMessageEdited()
      cleanupMessageDeleted()
      cleanupUserTyping()
      cleanupUserStoppedTyping()
      cleanupUserMentioned()
      cleanupError()
    }
  }, [channelId, isChatConnected, chatOn, dispatch, user?.id])

  // Mark channel as read when messages are loaded
  useEffect(() => {
    if (channelId && isTextChannel && messagesByChannel[channelId] && messagesByChannel[channelId].length > 0) {
      // Get the latest message ID (messages are ordered by createdAt, newest at the end)
      const messages = messagesByChannel[channelId]
      const latestMessage = messages[messages.length - 1]
      messagesApi
        .markChannelAsRead(channelId, latestMessage.id)
        .then(() => dispatch(clearChannelUnread(channelId)))
        .catch((error) => {
          console.error("Failed to mark channel as read:", error)
        })
    }
  }, [channelId, isTextChannel, messagesByChannel, dispatch])

  // Show VoiceRoom for voice channels
  if (!isTextChannel) {
    return (
      <div className="flex h-full flex-col bg-background">
        {/* Channel Header */}
        <div className="h-12 border-b border-border px-4 flex items-center shadow-sm flex-shrink-0">
          <Mic className="h-5 w-5 text-muted-foreground mr-2 flex-shrink-0" />
          <h2 className="text-base font-semibold text-foreground truncate">
            {currentChannel?.name || "Voice Channel"}
          </h2>
        </div>

        {/* VoiceRoom - ENABLED */}
        <div className="flex-1 p-4">
          <VoiceRoom />
        </div>
      </div>
    )
  }

  return (
    <div className="flex h-full flex-col bg-background">
      {/* Channel Header */}
      <div className="h-12 border-b border-border px-4 flex items-center justify-between shadow-sm flex-shrink-0">
        <div className="flex items-center flex-1 min-w-0">
          {currentChannel?.type === ChannelType.Announcement ? (
            <Megaphone className="h-5 w-5 text-muted-foreground mr-2 flex-shrink-0" />
          ) : (
            <Hash className="h-5 w-5 text-muted-foreground mr-2 flex-shrink-0" />
          )}
          <h2 className="text-base font-semibold text-foreground truncate">
            {currentChannel?.name || `Channel ${channelId?.substring(0, 8)}...`}
          </h2>
          {currentChannel?.topic && (
            <span className="ml-2 text-xs text-muted-foreground truncate hidden md:inline">
              {currentChannel.topic}
            </span>
          )}
        </div>
        <Button
          variant="ghost"
          size="icon"
          onClick={() => setShowMentionsPanel(true)}
          className="h-8 w-8 relative flex-shrink-0"
          title="Mentions"
        >
          <Bell className="h-4 w-4" />
          {unreadCount > 0 && (
            <span className="absolute -top-1 -right-1 bg-red-500 text-white text-xs rounded-full h-5 w-5 flex items-center justify-center font-semibold">
              {unreadCount > 99 ? "99+" : unreadCount}
            </span>
          )}
        </Button>
      </div>

      {/* Message List */}
      <MessageList channelId={channelId!} />

      {/* Typing Indicator */}
      <TypingIndicator channelId={channelId!} />

      {/* Message Composer */}
      <MessageComposer channelId={channelId!} />

      {/* Mentions Panel */}
      <MentionsPanel
        open={showMentionsPanel}
        onClose={() => setShowMentionsPanel(false)}
      />
    </div>
  )
}

