import * as React from "react"
import { cn } from "@/lib/utils"

const Label = React.forwardRef<HTMLLabelElement, React.LabelHTMLAttributes<HTMLLabelElement>>(
  ({ className, ...props }, ref) => {
    return (
      // The label stays inline inside its own block: margins from a parent's
      // space-y-* have no effect on an inline element
      <div>
        <label
          ref={ref}
          className={cn("text-sm font-medium leading-none", className)}
          {...props}
        />
      </div>
    )
  }
)
Label.displayName = "Label"

export { Label }

