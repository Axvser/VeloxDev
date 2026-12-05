import {Composition} from 'remotion';
import {Promo} from './Promo';

export const RemotionRoot = () => {
  return (
    <Composition
      id="VeloxDevPromo"
      component={Promo}
      durationInFrames={540}
      fps={30}
      width={1280}
      height={720}
    />
  );
};
