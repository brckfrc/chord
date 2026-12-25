import { useSyncExternalStore } from "react"

export interface Toast {
  id: string
  title?: string
  description?: string
  variant?: "default" | "destructive"
}

const TOAST_LIMIT = 3
const TOAST_DURATION_MS = 5000

// The list lives outside React so that every useToast() caller and <Toaster /> share it.
let toasts: Toast[] = []
let toastCount = 0
const listeners = new Set<() => void>()

function setToasts(next: Toast[]) {
  toasts = next
  listeners.forEach((listener) => listener())
}

function subscribe(listener: () => void) {
  listeners.add(listener)
  return () => {
    listeners.delete(listener)
  }
}

function getSnapshot() {
  return toasts
}

function dismiss(toastId: string) {
  setToasts(toasts.filter((t) => t.id !== toastId))
}

function toast(props: Omit<Toast, "id">) {
  const id = (++toastCount).toString()

  setToasts([...toasts, { ...props, id }].slice(-TOAST_LIMIT))
  setTimeout(() => dismiss(id), TOAST_DURATION_MS)

  return {
    id,
    dismiss: () => dismiss(id),
  }
}

export function useToast() {
  return {
    toast,
    dismiss,
    toasts: useSyncExternalStore(subscribe, getSnapshot),
  }
}
