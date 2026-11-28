import { Slot } from "@radix-ui/react-slot";
import type { ComponentPropsWithRef } from "react";

type ButtonLinkProps = ComponentPropsWithRef<"a"> & {
  variant?: "primary" | "ghost";
};

export default function ButtonLink({
  variant,
  className,
  ...props
}: ButtonLinkProps) {
  return (
    <Slot className={["button", variant, className].filter(Boolean).join(" ")}>
      <a {...props} />
    </Slot>
  );
}
