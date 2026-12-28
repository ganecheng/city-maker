import { ModRegistrar } from "cs2/modding";
import { CityMakerTopLeft } from "mods/cityMakerTopLeft";

const register: ModRegistrar = (moduleRegistry) => {
  moduleRegistry.append("GameTopLeft", CityMakerTopLeft);
};

export default register;
