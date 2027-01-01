import type { AssetKind } from '@/api/types'

/** Chart colors stay apart for color-blind readers and on both themes; check that again before adding one. */
export const ASSET_KINDS: Record<AssetKind, { label: string; color: string }> = {
  Cash: { label: 'Cash', color: '#3b78c4' },
  RealEstate: { label: 'Real estate', color: '#d9731f' },
  Investment: { label: 'Investments', color: '#1b9e77' },
}
