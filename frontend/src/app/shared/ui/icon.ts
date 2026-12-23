import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  computed,
  effect,
  inject,
  input,
} from '@angular/core';
import {
  Activity,
  ArrowLeft,
  ChartColumn,
  Ban,
  BookOpen,
  Bot,
  Check,
  CheckCheck,
  ChevronDown,
  ChevronRight,
  CircleAlert,
  CircleCheck,
  CircleHelp,
  Clock,
  Cpu,
  Database,
  FileText,
  Filter,
  Info,
  LayoutGrid,
  LoaderCircle,
  LogOut,
  MessageSquare,
  Moon,
  Paperclip,
  Play,
  Plus,
  RefreshCw,
  Search,
  Send,
  Settings2,
  Shield,
  ShieldAlert,
  SlidersHorizontal,
  Sparkles,
  SquareCheck,
  Sun,
  Trash2,
  TriangleAlert,
  Upload,
  User,
  Workflow,
  X,
  Zap,
  ArrowUp,
  ArrowRight,
  ChevronUp,
  Code,
  Coins,
  Copy,
  ExternalLink,
  Gauge,
  Globe,
  KeyRound,
  Lightbulb,
  Lock,
  PanelLeftClose,
  PanelLeftOpen,
  Pause,
  Rocket,
  ShieldCheck,
  Square,
  Users,
  Layers,
  PackageSearch,
  type IconNode,
} from 'lucide';

/**
 * The application's icon vocabulary.
 *
 * Keys are what an icon MEANS here; values are the Lucide glyph that expresses it. Templates ask
 * for `name="knowledge"`, never for `name="book-open"` - so changing which glyph represents
 * knowledge is one line in this file rather than a search across every template, and two screens
 * cannot drift into using different pictures for the same concept.
 *
 * Lucide rather than a hand-drawn set: its glyphs already share one grid, one stroke weight and
 * one set of terminals, which is what makes a set read as a set rather than as icons collected
 * from different places. Imported by name, so only the icons listed here reach the bundle.
 */
const ICONS = {
  // Navigation
  chat: MessageSquare,
  knowledge: BookOpen,
  workflows: Workflow,
  approvals: SquareCheck,
  capabilities: SlidersHorizontal,

  // Identity and chrome
  user: User,
  logout: LogOut,
  brand: Sparkles,
  light: Sun,
  dark: Moon,
  system: LayoutGrid,

  // Actions
  send: Send,
  upload: Upload,
  attach: Paperclip,
  search: Search,
  refresh: RefreshCw,
  filter: Filter,
  add: Plus,
  remove: Trash2,
  close: X,
  back: ArrowLeft,
  run: Play,
  settings: Settings2,

  // Status and outcome
  pending: Clock,
  running: LoaderCircle,
  succeeded: CircleCheck,
  failed: CircleAlert,
  denied: Ban,
  approved: CheckCheck,
  check: Check,
  warning: TriangleAlert,
  info: Info,
  help: CircleHelp,

  // Domain
  document: FileText,
  model: Cpu,
  retrieval: Database,
  capability: Zap,
  guardrail: Shield,
  risk: ShieldAlert,
  agent: Bot,
  activity: Activity,
  chart: ChartColumn,
  chevronRight: ChevronRight,
  chevronDown: ChevronDown,
  chevronUp: ChevronUp,
  arrowUp: ArrowUp,
  arrowRight: ArrowRight,
  stop: Square,
  pause: Pause,
  copy: Copy,
  expand: PanelLeftOpen,
  collapse: PanelLeftClose,
  external: ExternalLink,
  code: Code,
  coins: Coins,
  gauge: Gauge,
  research: Globe,
  key: KeyRound,
  idea: Lightbulb,
  lock: Lock,
  launch: Rocket,
  verified: ShieldCheck,
  users: Users,
  layers: Layers,
  lookup: PackageSearch,
} satisfies Record<string, IconNode>;

/** Every icon the application can render. A typo is a compile error, not a blank square. */
export type IconName = keyof typeof ICONS;

const SVG_NS = 'http://www.w3.org/2000/svg';

/**
 * Renders one icon.
 *
 * The SVG is built with createElementNS from Lucide's own data rather than assembled as an HTML
 * string, so there is no markup parsing step and no sanitizer bypass anywhere in the icon path.
 * That matters more here than it looks: icons are used on every screen, and a component that
 * takes a string and trusts it is exactly the kind of thing that later gets handed a value from
 * an API "just this once".
 */
@Component({
  selector: 'app-icon',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: '',
  styles: [
    `
      :host {
        display: inline-flex;
        flex: none;
        line-height: 0;
      }

      :host(.spin) {
        animation: icon-spin 0.9s linear infinite;
      }

      @keyframes icon-spin {
        to {
          transform: rotate(360deg);
        }
      }

    `,
  ],
})
export class IconComponent {
  private readonly host = inject(ElementRef<HTMLElement>);

  readonly name = input.required<IconName>();
  readonly size = input(16);

  /**
   * Accessible name. Omitted by default, and that is the right default: nearly every icon here
   * sits beside its own text label, so naming the picture too would make a screen reader announce
   * the same thing twice. Set it only when the icon is genuinely the only label.
   */
  readonly label = input<string | null>(null);

  /**
   * Lucide draws at 2px on a 24px grid. Below ~16px that reads heavy, so small icons thin out
   * slightly; the set still looks uniform because the ratio of stroke to size barely moves.
   */
  private readonly strokeWidth = computed(() => (this.size() <= 14 ? 1.75 : 2));

  constructor() {
    effect(() => {
      const svg = document.createElementNS(SVG_NS, 'svg');

      svg.setAttribute('xmlns', SVG_NS);
      svg.setAttribute('width', String(this.size()));
      svg.setAttribute('height', String(this.size()));
      svg.setAttribute('viewBox', '0 0 24 24');
      svg.setAttribute('fill', 'none');
      svg.setAttribute('stroke', 'currentColor');
      svg.setAttribute('stroke-width', String(this.strokeWidth()));
      svg.setAttribute('stroke-linecap', 'round');
      svg.setAttribute('stroke-linejoin', 'round');

      const label = this.label();

      if (label) {
        svg.setAttribute('role', 'img');
        svg.setAttribute('aria-label', label);
      } else {
        svg.setAttribute('aria-hidden', 'true');
      }

      for (const [tag, attributes] of ICONS[this.name()]) {
        const child = document.createElementNS(SVG_NS, tag);

        for (const [key, value] of Object.entries(attributes)) {
          child.setAttribute(key, String(value));
        }

        svg.appendChild(child);
      }

      this.host.nativeElement.replaceChildren(svg);
    });
  }
}
