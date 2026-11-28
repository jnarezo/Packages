import * as NavigationMenu from "@radix-ui/react-navigation-menu";
import { SiGithub } from "react-icons/si";
import ButtonLink from "./ButtonLink";

export default function SiteHeader({
  repository,
  base,
}: {
  repository: string;
  base: string;
}) {
  return (
    <header className="site-header">
      <NavigationMenu.Root className="wrap" aria-label="Main navigation">
        <NavigationMenu.List className="nav-links">
          <NavigationMenu.Item>
            <NavigationMenu.Link
              className="brand"
              href={base}
              aria-label="Packages home"
            >
              <img
                src={`${base}images/icon.png`}
                alt=""
                width="32"
                height="32"
              />
              <span className="brand-title">Packages</span>
            </NavigationMenu.Link>
          </NavigationMenu.Item>
          <li className="nav-divider" aria-hidden="true" />
          <NavigationMenu.Item>
            <NavigationMenu.Link className="nav-feature" href="#features">
              Features
            </NavigationMenu.Link>
          </NavigationMenu.Item>
          <NavigationMenu.Item className="nav-github">
            <NavigationMenu.Link asChild>
              <ButtonLink
                href={repository}
                variant="ghost"
                aria-label="Packages on GitHub"
                title="GitHub"
              >
                <SiGithub size={20} aria-hidden="true" focusable="false" />
              </ButtonLink>
            </NavigationMenu.Link>
          </NavigationMenu.Item>
          <NavigationMenu.Item>
            <NavigationMenu.Link asChild>
              <ButtonLink href="#download" className="compact">
                Download
              </ButtonLink>
            </NavigationMenu.Link>
          </NavigationMenu.Item>
        </NavigationMenu.List>
      </NavigationMenu.Root>
    </header>
  );
}
